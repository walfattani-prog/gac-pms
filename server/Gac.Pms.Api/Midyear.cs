using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

public record MidyearItemReq(string ItemType, int ItemKey, string? Progress, int? Rating);
public record MidyearDevReq(int DevSortOrder, string? Status, string? ScheduleChange, string? Justification);
public record MidyearReq(bool Document, DateTime? MeetingDate, string? Gaps, string? CorrectivePlan, int? OverallPrelim, List<MidyearItemReq>? Items, List<MidyearDevReq>? DevUpdates);

/// <summary>
/// المراجعة نصف السنوية (PR-05): يوثّق المدير المباشر لكل هدف أو معيار وجدارة الإنجاز حتى تاريخه وتقييماً مبدئياً،
/// والفجوات والخطة التصحيحية وتاريخ الاجتماع، ويحدّث خطة التطوير؛ ثم يطّلع الموظف ويؤكد (US-14 إلى US-16).
/// لا تقييم ذاتي ولا نتيجة شاملة محتسبة (BR-MID-01)، والتوثيق إلزامي (BR-MID-02)، وزر الإخطار للموظف خلال 15 يوم عمل
/// بعد نهاية المرحلة إن لم تُوثَّق مراجعته (BR-MID-03)، والتقدير المبدئي 1 أو 2 يفتح ملف متابعة (BR-MID-04).
/// </summary>
public static class Midyear
{
    public const int NoticeWorkDays = 15;
    private static readonly string[] Documented = ["documented", "acknowledged"];

    public sealed class ReviewRow
    {
        public int Id { get; set; }
        public int CycleEmployeeId { get; set; }
        public string State { get; set; } = "";
        public int PlanVersion { get; set; }
        public DateTime? MeetingDate { get; set; }
        public string Gaps { get; set; } = "";
        public string CorrectivePlan { get; set; } = "";
        public int? OverallPrelim { get; set; }
        public int? DocumentedBy { get; set; }
        public DateTime? DocumentedAt { get; set; }
        public DateTime? AcknowledgedAt { get; set; }
        public string EmployeeComment { get; set; } = "";
    }

    public sealed record Item(string ItemType, int ItemKey, string Title, string Group);
    public sealed record DevLine(int DevSortOrder, string Title);

    private sealed record Phase(bool CycleOpen, bool IsOpen, DateTime OpensOn, DateTime ClosesOn, string Name, DateOnly NoticeUntil);

    private static async Task<Phase?> PhaseOf(SqlConnection db, int cycleId, IDbTransaction? tx)
    {
        var p = await db.QuerySingleOrDefaultAsync<(string Status, bool IsOpen, DateTime OpensOn, DateTime ClosesOn, string Name)>(
            @"SELECT c.[Status], p.IsOpen, p.OpensOn, p.ClosesOn, p.Name FROM dbo.Cycles c JOIN dbo.CyclePhases p ON p.CycleId = c.Id AND p.Code = 'midyear' WHERE c.Id = @cycleId",
            new { cycleId }, tx);
        if (p.Name is null) return null;
        var until = WorkDays.Add(DateOnly.FromDateTime(p.ClosesOn), NoticeWorkDays, await WorkDays.Holidays(db, tx));
        return new(p.Status == "open", p.IsOpen, p.OpensOn, p.ClosesOn, p.Name, until);
    }

    /// <summary>بنود المراجعة من الإصدار النافذ: الأهداف (أو معايير الأداء) ثم الجدارات، وأنشطة خطة التطوير.</summary>
    public static async Task<(List<Item> Items, List<DevLine> Dev)> Template(SqlConnection db, RecordRow r, IDbTransaction? tx)
    {
        using var g = await db.QueryMultipleAsync(@"
SELECT g.SortOrder, g.Kind, g.[Text], q.Title FROM dbo.Goals g LEFT JOIN dbo.QualGoals q ON q.Id = g.QualGoalId WHERE g.CycleEmployeeId = @id ORDER BY g.SortOrder;
SELECT CAST(ISNULL(l.HasStandards, 0) AS BIT) FROM dbo.CycleEmployees r LEFT JOIN dbo.JobLevels l ON l.CycleId = r.CycleId AND l.Code = r.LevelCode WHERE r.Id = @id;
SELECT Id, Name FROM dbo.PerfStandards WHERE IsActive = 1 ORDER BY SortOrder;
SELECT c.Id, c.Name FROM dbo.RecordCompetencies rc JOIN dbo.Competencies c ON c.Id = rc.CompetencyId WHERE rc.CycleEmployeeId = @id ORDER BY c.Kind, c.SortOrder;
SELECT d.SortOrder, d.DevGoal, c.Name FROM dbo.DevPlanItems d LEFT JOIN dbo.Competencies c ON c.Id = d.CompetencyId WHERE d.CycleEmployeeId = @id ORDER BY d.SortOrder;",
            new { id = r.Id }, tx);
        var goals = await g.ReadAsync<(int SortOrder, string Kind, string Text, string? Title)>();
        var hasStandards = await g.ReadSingleAsync<bool>();
        var standards = await g.ReadAsync<(int Id, string Name)>();
        var comps = await g.ReadAsync<(int Id, string Name)>();
        var dev = await g.ReadAsync<(int SortOrder, string DevGoal, string? Competency)>();
        var items = new List<Item>();
        if (hasStandards) items.AddRange(standards.Select(s => new Item("standard", s.Id, s.Name, "معايير الأداء")));
        else items.AddRange(goals.Select(x => new Item("goal", x.SortOrder, x.Kind == "qual" ? "هدف نوعي: " + (x.Title ?? "") : x.Text, "الأهداف")));
        items.AddRange(comps.Select(c => new Item("competency", c.Id, c.Name, "الجدارات")));
        return (items, dev.Select(d => new DevLine(d.SortOrder, d.DevGoal == "" ? d.Competency ?? "بند تطوير" : d.DevGoal)).ToList());
    }

    public static void Map(RouteGroupBuilder api)
    {
        // توثيق المراجعة أو حفظها مسودة (US-14، US-15)
        api.MapPut("/planning/records/{id:int}/midyear", async (HttpContext ctx, int id, MidyearReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var r = await Planning.LoadRecord(db, id, tx);
            var roles = await Planning.RolesFor(db, me, r, tx);
            if (!roles.Manager) throw Forbidden("يوثّق المراجعة نصف السنوية المدير المباشر أو من يفوّضه.");
            var phase = await PhaseOf(db, r.CycleId, tx) ?? throw Bad("لا توجد مرحلة مراجعة نصف سنوية في هذه الدورة.");
            if (!phase.CycleOpen || !phase.IsOpen) throw Bad("مرحلة المراجعة نصف السنوية غير مفتوحة.");
            if (!r.IsIncluded || r.State == "not_required") throw Bad("هذا الموظف غير مشمول بالمراجعة.");
            var current = await db.QuerySingleOrDefaultAsync<ReviewRow>("SELECT * FROM dbo.MidyearReviews WHERE CycleEmployeeId = @id", new { id }, tx);
            var from = current?.State ?? "not_started";
            var action = req.Document ? "document" : "save";
            var t = await db.QuerySingleOrDefaultAsync<string>("SELECT ToState FROM dbo.WfTransitions WHERE Stage = 'midyear' AND Action = @action AND FromState = @from", new { action, from }, tx)
                ?? throw Bad(from == "acknowledged" ? "اطّلع الموظف على المراجعة وأُغلقت؛ لإعادة فتحها راجع مختص إدارة الأداء." : "لا يمكن حفظ المراجعة مسودةً بعد توثيقها؛ وثّقها مباشرة.");

            var (items, dev) = await Template(db, r, tx);
            var given = (req.Items ?? []).ToDictionary(x => (x.ItemType, x.ItemKey));
            var givenDev = (req.DevUpdates ?? []).ToDictionary(x => x.DevSortOrder);
            var statuses = (await db.QueryAsync<string>("SELECT Code FROM dbo.ListItems WHERE ListCode = 'dev_status' AND IsActive = 1", transaction: tx)).ToHashSet();
            var today = AppClock.Today.ToDateTime(TimeOnly.MinValue);
            if (req.MeetingDate is DateTime md && md.Date > today) throw Bad("تاريخ الاجتماع في المستقبل.");
            if (req.OverallPrelim is int ov && ov is < 1 or > 5) throw Bad("التقدير المبدئي العام من 1 إلى 5.");
            foreach (var x in given.Values) if (x.Rating is int rt && rt is < 1 or > 5) throw Bad("التقييم المبدئي من 1 إلى 5.");

            // BR-MID-02: التوثيق إلزامي ومكتمل
            if (req.Document)
            {
                var missing = new List<string>();
                if (req.MeetingDate is null) missing.Add("تاريخ الاجتماع");
                foreach (var it in items)
                {
                    given.TryGetValue((it.ItemType, it.ItemKey), out var v);
                    if (it.ItemType != "competency" && string.IsNullOrWhiteSpace(v?.Progress)) missing.Add($"الإنجاز حتى تاريخه: {Short(it.Title)}");
                    if (v?.Rating is null) missing.Add($"التقييم المبدئي: {Short(it.Title)}");
                }
                if (string.IsNullOrWhiteSpace(req.Gaps)) missing.Add("الفجوات");
                if (string.IsNullOrWhiteSpace(req.CorrectivePlan)) missing.Add("الخطة التصحيحية");
                if (req.OverallPrelim is null) missing.Add("التقدير المبدئي العام");
                foreach (var d in dev)
                {
                    givenDev.TryGetValue(d.DevSortOrder, out var u);
                    if (u is null || !statuses.Contains(u.Status ?? "")) missing.Add($"حالة نشاط التطوير: {Short(d.Title)}");
                    else if (!string.IsNullOrWhiteSpace(u.ScheduleChange) && string.IsNullOrWhiteSpace(u.Justification)) missing.Add($"تبرير تغيير الجدول أو الموارد: {Short(d.Title)}");
                }
                if (missing.Count > 0) throw new RuleException(missing.Select(m => new Issue("BR-MID-02", m, true)).ToList());
            }

            var before = current is null ? null : await Snapshot(db, current.Id, tx);
            var now = AppClock.UtcNow;
            var rid = current?.Id ?? await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.MidyearReviews (CycleEmployeeId, [State], PlanVersion, CreatedAt, UpdatedAt)
 OUTPUT INSERTED.Id VALUES (@id, 'draft', @v, @now, @now)", new { id, v = r.PlanVersion, now }, tx);
            await db.ExecuteAsync(@"UPDATE dbo.MidyearReviews SET [State] = @t, PlanVersion = @v, MeetingDate = @md, Gaps = @gaps, CorrectivePlan = @plan, OverallPrelim = @ov, UpdatedAt = @now,
 DocumentedBy = CASE WHEN @doc = 1 THEN @u ELSE DocumentedBy END, DocumentedAt = CASE WHEN @doc = 1 THEN @now ELSE DocumentedAt END,
 OnBehalfOfEmployeeId = CASE WHEN @doc = 1 THEN @behalf ELSE OnBehalfOfEmployeeId END WHERE Id = @rid",
                new { rid, t, v = r.PlanVersion, md = req.MeetingDate?.Date, gaps = (req.Gaps ?? "").Trim(), plan = (req.CorrectivePlan ?? "").Trim(), ov = req.OverallPrelim, now,
                    doc = req.Document ? 1 : 0, u = me.UserId, behalf = roles.ManagerActingFor }, tx);
            await db.ExecuteAsync("DELETE FROM dbo.MidyearItems WHERE ReviewId = @rid; DELETE FROM dbo.MidyearDevUpdates WHERE ReviewId = @rid;", new { rid }, tx);
            foreach (var it in items)
            {
                given.TryGetValue((it.ItemType, it.ItemKey), out var v);
                await db.ExecuteAsync("INSERT INTO dbo.MidyearItems (ReviewId, ItemType, ItemKey, Title, Progress, Rating) VALUES (@rid, @type, @key, @title, @progress, @rating)",
                    new { rid, type = it.ItemType, key = it.ItemKey, title = it.Title, progress = (v?.Progress ?? "").Trim(), rating = v?.Rating }, tx);
            }
            foreach (var d in dev)
            {
                givenDev.TryGetValue(d.DevSortOrder, out var u);
                await db.ExecuteAsync(@"INSERT INTO dbo.MidyearDevUpdates (ReviewId, DevSortOrder, Title, [Status], ScheduleChange, Justification) VALUES (@rid, @s, @title, @status, @change, @just)",
                    new { rid, s = d.DevSortOrder, title = d.Title, status = statuses.Contains(u?.Status ?? "") ? u!.Status! : "ongoing", change = (u?.ScheduleChange ?? "").Trim(), just = (u?.Justification ?? "").Trim() }, tx);
            }
            await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, OnBehalfOfEmployeeId, Note, At)
 VALUES (@id, 'midyear', @action, @from, @t, @u, @behalf, N'', @now)", new { id, action, from, t, u = me.UserId, behalf = roles.ManagerActingFor, now }, tx);
            var name = await Planning.EmployeeName(db, r.EmployeeId, tx);
            await Audit(db, tx, me, req.Document ? "توثيق المراجعة نصف السنوية" : "حفظ مسودة المراجعة نصف السنوية", "midyear", id, name, before, await Snapshot(db, rid, tx));

            if (req.Document)
            {
                if (from != "documented") await Notify.Planning(db, tx, "NT-MIDD", r, r.EmployeeId, new() { ["author"] = me.DisplayName });
                // BR-MID-04 وBR-LOW-01: التقدير المبدئي 1 أو 2 يفتح ملف متابعة آلياً
                if (req.OverallPrelim is int o && o <= 2) await LowPerf.OpenIfNone(db, tx, r, "midyear", o);
            }
            await tx.CommitAsync();
            return Results.Ok(new { state = t });
        });

        // اطلاع الموظف وتأكيده مع تعليق اختياري (US-16)
        api.MapPost("/planning/records/{id:int}/midyear/acknowledge", async (HttpContext ctx, int id, TextReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var r = await Planning.LoadRecord(db, id, tx);
            if (me.EmployeeId != r.EmployeeId) throw Forbidden("يؤكد الاطلاع الموظف نفسه.");
            var rv = await db.QuerySingleOrDefaultAsync<ReviewRow>("SELECT * FROM dbo.MidyearReviews WHERE CycleEmployeeId = @id", new { id }, tx);
            if (rv?.State != "documented") throw Bad("لا توجد مراجعة موثقة بانتظار اطلاعك.");
            var comment = (req.Text ?? "").Trim();
            var now = AppClock.UtcNow;
            await db.ExecuteAsync("UPDATE dbo.MidyearReviews SET [State] = 'acknowledged', AcknowledgedAt = @now, EmployeeComment = @comment, UpdatedAt = @now WHERE Id = @rid", new { rid = rv.Id, now, comment }, tx);
            await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, Note, At) VALUES (@id, 'midyear', 'acknowledge', 'documented', 'acknowledged', @u, @comment, @now)",
                new { id, u = me.UserId, comment, now }, tx);
            await Audit(db, tx, me, "اطلاع الموظف على المراجعة نصف السنوية", "midyear", id, await Planning.EmployeeName(db, r.EmployeeId, tx), after: comment);
            await Notify.ToManager(db, tx, "NT-MIDA", r, new() { ["note"] = comment == "" ? "" : "تعليقه: " + comment });
            await tx.CommitAsync();
            return Results.NoContent();
        });

        api.MapPost("/planning/records/{id:int}/midyear/reopen", async (HttpContext ctx, int id, ReasonReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            var reason = Clean(req.Reason);
            if (reason == "") throw Bad("اكتب سبب إعادة الفتح (BR-WF-01).");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var r = await Planning.LoadRecord(db, id, tx);
            if (await db.ExecuteAsync("UPDATE dbo.MidyearReviews SET [State] = 'documented', UpdatedAt = @now WHERE CycleEmployeeId = @id AND [State] = 'acknowledged'", new { id, now = AppClock.UtcNow }, tx) == 0)
                throw Bad("لا توجد مراجعة مغلقة لإعادة فتحها.");
            await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, Note, At) VALUES (@id, 'midyear', 'reopen', 'acknowledged', 'documented', @u, @reason, @now)",
                new { id, u = me.UserId, reason, now = AppClock.UtcNow }, tx);
            await Audit(db, tx, me, "إعادة فتح المراجعة نصف السنوية", "midyear", id, await Planning.EmployeeName(db, r.EmployeeId, tx), reason: reason);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // زر الإخطار بعدم إجراء المراجعة (US-17، BR-MID-03)
        api.MapPost("/planning/records/{id:int}/midyear/notice", async (HttpContext ctx, int id, TextReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var r = await Planning.LoadRecord(db, id, tx);
            if (me.EmployeeId != r.EmployeeId) throw Forbidden("يُرسل الإخطار الموظف نفسه.");
            var phase = await PhaseOf(db, r.CycleId, tx) ?? throw Bad("لا توجد مرحلة مراجعة نصف سنوية.");
            var state = await db.ExecuteScalarAsync<string?>("SELECT [State] FROM dbo.MidyearReviews WHERE CycleEmployeeId = @id", new { id }, tx);
            if (!NoticeOpen(phase, state)) throw Bad($"يُتاح الإخطار من اليوم التالي لنهاية المرحلة حتى {phase.NoticeUntil:yyyy-MM-dd} إذا لم تُوثَّق المراجعة (BR-MID-03).");
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.MidyearNotices WHERE CycleEmployeeId = @id", new { id }, tx) > 0) throw Bad("أرسلت الإخطار من قبل.");
            var comment = (req.Text ?? "").Trim();
            await db.ExecuteAsync("INSERT INTO dbo.MidyearNotices (CycleEmployeeId, Comment, CreatedAt) VALUES (@id, @comment, @now)", new { id, comment, now = AppClock.UtcNow }, tx);
            await Audit(db, tx, me, "إخطار بعدم إجراء المراجعة نصف السنوية", "midyear", id, await Planning.EmployeeName(db, r.EmployeeId, tx), after: comment);
            var vars = new Dictionary<string, string> { ["note"] = comment };
            await Notify.ToManager(db, tx, "NT-06", r, vars);
            await LowPerf.ToSpecialists(db, tx, "NT-06", r, vars);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // متابعة الالتزام بالمراجعة نصف السنوية، ضمن نطاق المستخدم
        api.MapGet("/midyear/{cycleId:int}/compliance", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var scope = await Scope(db, me);
            var phase = await PhaseOf(db, cycleId, null);
            var rows = (await db.QueryAsync<ComplianceRow>(@"SELECT r.Id, r.EmployeeId, e.FullName, e.JobTitle, e.ExecDeptId, e.DepartmentId, m.FullName AS ManagerName,
 ISNULL(v.[State], 'not_started') AS [State], v.DocumentedAt, v.AcknowledgedAt, n.CreatedAt AS NoticeAt
 FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId LEFT JOIN dbo.Employees m ON m.Id = r.ManagerId
 LEFT JOIN dbo.MidyearReviews v ON v.CycleEmployeeId = r.Id LEFT JOIN dbo.MidyearNotices n ON n.CycleEmployeeId = r.Id
 WHERE r.CycleId = @cycleId AND r.IsIncluded = 1 AND r.[State] <> 'not_required'", new { cycleId })).Where(x => scope.Contains(x.EmployeeId)).ToList();
            var today = AppClock.Today.ToDateTime(TimeOnly.MinValue);
            foreach (var x in rows) x.Late = phase is not null && !Documented.Contains(x.State) && today > phase.ClosesOn;
            return Results.Ok(new { rows, phase = phase is null ? null : new { phase.Name, phase.OpensOn, phase.ClosesOn, phase.IsOpen, noticeUntil = phase.NoticeUntil } });
        });
    }

    private static bool NoticeOpen(Phase p, string? state)
    {
        var today = AppClock.Today;
        return p.CycleOpen && !Documented.Contains(state ?? "") && today > DateOnly.FromDateTime(p.ClosesOn) && today <= p.NoticeUntil;
    }

    private static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s;

    private static async Task<object> Snapshot(SqlConnection db, int rid, IDbTransaction? tx)
    {
        var rv = await db.QuerySingleAsync<ReviewRow>("SELECT * FROM dbo.MidyearReviews WHERE Id = @rid", new { rid }, tx);
        var items = await db.QueryAsync("SELECT ItemType, ItemKey, Title, Progress, Rating FROM dbo.MidyearItems WHERE ReviewId = @rid ORDER BY Id", new { rid }, tx);
        var dev = await db.QueryAsync("SELECT DevSortOrder, Title, [Status], ScheduleChange, Justification FROM dbo.MidyearDevUpdates WHERE ReviewId = @rid ORDER BY DevSortOrder", new { rid }, tx);
        return new { rv.State, rv.MeetingDate, rv.Gaps, rv.CorrectivePlan, rv.OverallPrelim, items, dev };
    }

    /// <summary>ما يُعرض مع نموذج السجل. التقدير المبدئي العام وملف المتابعة لا يظهران للموظف (BR-MID-01، BR-LOW-03).</summary>
    public static async Task<object?> Info(SqlConnection db, Session me, RecordRow r, Planning.Roles roles)
    {
        var phase = await PhaseOf(db, r.CycleId, null);
        if (phase is null || r.State == "not_required" || !r.IsIncluded) return null;
        var today = AppClock.Today.ToDateTime(TimeOnly.MinValue);
        var rv = await db.QuerySingleOrDefaultAsync<ReviewRow>("SELECT * FROM dbo.MidyearReviews WHERE CycleEmployeeId = @id", new { id = r.Id });
        var (items, dev) = await Template(db, r, null);
        var saved = rv is null ? new List<(string ItemType, int ItemKey, string Progress, int? Rating)>() : (await db.QueryAsync<(string ItemType, int ItemKey, string Progress, int? Rating)>(
            "SELECT ItemType, ItemKey, Progress, Rating FROM dbo.MidyearItems WHERE ReviewId = @rid", new { rid = rv.Id })).ToList();
        var savedDev = rv is null ? new List<(int DevSortOrder, string Status, string ScheduleChange, string Justification)>() : (await db.QueryAsync<(int DevSortOrder, string Status, string ScheduleChange, string Justification)>(
            "SELECT DevSortOrder, [Status], ScheduleChange, Justification FROM dbo.MidyearDevUpdates WHERE ReviewId = @rid", new { rid = rv.Id })).ToList();
        var notice = await db.QuerySingleOrDefaultAsync<DateTime?>("SELECT CreatedAt FROM dbo.MidyearNotices WHERE CycleEmployeeId = @id", new { id = r.Id });
        var privileged = roles.Manager || roles.NextLevel || me.Has("specialist", "hr_exec", "admin");
        var employeeOnly = roles.Employee && !privileged;
        var state = rv?.State ?? "not_started";
        var visible = !employeeOnly || Documented.Contains(state); // يطّلع الموظف بعد التوثيق فقط
        var documentedBy = rv?.DocumentedBy is int db1 ? await db.ExecuteScalarAsync<string>("SELECT DisplayName FROM dbo.Users WHERE Id = @db1", new { db1 }) : null;
        object? lowPerf = null;
        if (privileged && !roles.Employee)
            lowPerf = await db.QuerySingleOrDefaultAsync("SELECT TOP 1 Id, [State], TriggerRating FROM dbo.LowPerfFiles WHERE CycleEmployeeId = @id ORDER BY Id DESC", new { id = r.Id });
        return new
        {
            phase = new { phase.Name, phase.OpensOn, phase.ClosesOn, phase.IsOpen, noticeUntil = phase.NoticeUntil, started = phase.IsOpen || today >= phase.OpensOn },
            state, documentedBy, documentedAt = rv?.DocumentedAt, acknowledgedAt = rv?.AcknowledgedAt, employeeComment = rv?.EmployeeComment, noticeAt = notice,
            meetingDate = visible ? rv?.MeetingDate : null,
            gaps = visible ? rv?.Gaps : null,
            correctivePlan = visible ? rv?.CorrectivePlan : null,
            overallPrelim = employeeOnly ? null : rv?.OverallPrelim,
            items = items.Select(it =>
            {
                var s = saved.FirstOrDefault(x => x.ItemType == it.ItemType && x.ItemKey == it.ItemKey);
                return new { it.ItemType, it.ItemKey, it.Title, it.Group, progress = visible ? s.Progress : null, rating = visible ? s.Rating : null };
            }),
            dev = dev.Select(d =>
            {
                var s = savedDev.FirstOrDefault(x => x.DevSortOrder == d.DevSortOrder);
                return new { d.DevSortOrder, d.Title, status = visible ? s.Status : null, scheduleChange = visible ? s.ScheduleChange : null, justification = visible ? s.Justification : null };
            }),
            lowPerf,
            can = new
            {
                edit = roles.Manager && phase.CycleOpen && phase.IsOpen && state != "acknowledged",
                acknowledge = roles.Employee && state == "documented",
                notice = roles.Employee && notice is null && NoticeOpen(phase, rv?.State),
                reopen = me.Has("specialist") && state == "acknowledged",
            },
        };
    }

    public sealed class ComplianceRow
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string FullName { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public int? ExecDeptId { get; set; }
        public int? DepartmentId { get; set; }
        public string? ManagerName { get; set; }
        public string State { get; set; } = "";
        public DateTime? DocumentedAt { get; set; }
        public DateTime? AcknowledgedAt { get; set; }
        public DateTime? NoticeAt { get; set; }
        public bool Late { get; set; }
    }

    // ---------------------------------------------------------------- الإعلان والتذكيرات
    /// <summary>US-13: إعلان بدء المرحلة لكل المشمولين عند فتحها.</summary>
    public static async Task Announce(SqlConnection db, IDbTransaction tx, int cycleId)
    {
        var c = await db.QuerySingleAsync<(string Name, DateTime ClosesOn)>(
            "SELECT c.Name, p.ClosesOn FROM dbo.Cycles c JOIN dbo.CyclePhases p ON p.CycleId = c.Id AND p.Code = 'midyear' WHERE c.Id = @cycleId", new { cycleId }, tx);
        var recs = await db.QueryAsync<(int Id, int EmployeeId)>("SELECT Id, EmployeeId FROM dbo.CycleEmployees WHERE CycleId = @cycleId AND IsIncluded = 1 AND [State] <> 'not_required'", new { cycleId }, tx);
        foreach (var x in recs)
            await Notify.Send(db, tx, "NT-01M", x.EmployeeId, x.Id, new() { ["cycle"] = c.Name, ["due"] = c.ClosesOn.ToString("yyyy-MM-dd") }, $"midopen-{x.Id}");
    }

    /// <summary>تذكير المدراء قبل نهاية المرحلة بـ 5 أيام عمل بمن لم تُوثَّق مراجعته.</summary>
    public static async Task<int> Reminders(SqlConnection db)
    {
        var sent = 0;
        var today = AppClock.Today;
        var holidays = await WorkDays.Holidays(db);
        var cycles = await db.QueryAsync<(int Id, DateTime ClosesOn)>(@"SELECT c.Id, p.ClosesOn FROM dbo.Cycles c JOIN dbo.CyclePhases p ON p.CycleId = c.Id AND p.Code = 'midyear'
 WHERE c.[Status] = 'open' AND p.IsOpen = 1");
        foreach (var c in cycles)
        {
            var due = DateOnly.FromDateTime(c.ClosesOn);
            if (today > due || WorkDays.Between(today, due, holidays) > 5) continue;
            var recs = await db.QueryAsync<RecordRow>(Planning.RecordSelect + @" WHERE CycleId = @id AND IsIncluded = 1 AND [State] <> 'not_required' AND ManagerId IS NOT NULL
 AND Id NOT IN (SELECT CycleEmployeeId FROM dbo.MidyearReviews WHERE [State] IN ('documented', 'acknowledged'))", new { id = c.Id });
            foreach (var r in recs)
            {
                await Notify.ToManager(db, null, "NT-MIDX", r, new() { ["due"] = due.ToString("yyyy-MM-dd") }, $"midx-{r.Id}-{due:yyyyMMdd}");
                sent++;
            }
        }
        return sent;
    }
}
