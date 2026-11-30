using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

public record GrvItemReq(string ItemType, int ItemKey, string? Justification, string? Example);
public record GrievanceReq(List<GrvItemReq>? Items, bool Declaration, List<AttachmentReq>? Attachments);
public record GrvCheckReq(string? Decision, string? Note);
public record GrvNoteReq(string? Kind, DateTime? Date, string? Text);
public record GrvRecommendReq(string? Recommendation, int? ProposedRating, string? View);
public record CommitteeReq(List<TeamMemberReq>? Members);

/// <summary>
/// التظلم (PR-09): طلب واحد للموظف في الدورة على نتيجته النهائية خلال 30 يوم عمل من الإبلاغ (BR-GRV-01)، بعناصر محددة ومبرراتها
/// ودليل وإقرار (BR-GRV-02)؛ يتحقق منه المختص ويحيله للجنة، وأعضاء اللجنة يرون المحال فقط ويُستبعد ذو العلاقة المباشرة (BR-ROL-04)؛
/// توصي اللجنة ويولّد الأمين المحضر، ويعتمده الرئيس التنفيذي فتُحدَّث النتيجة آلياً ويُبلَّغ الموظف ومديره معاً (BR-GRV-04)،
/// ولو تجاوزت مقاعد الوحدة (BR-GRV-05)، ويُرسل التعديل لنظام الرواتب بحركة تصحيحية (BR-GRV-06).
/// </summary>
public static class Grievance
{
    public const int WindowWorkDays = 30;
    public const int MinutesWorkDays = 5;
    private static readonly string[] Hr = ["specialist", "hr_exec", "admin"];
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf", [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg",
    };

    public sealed class Row
    {
        public int Id { get; set; }
        public int CycleEmployeeId { get; set; }
        public string State { get; set; } = "";
        public bool Declaration { get; set; }
        public int OriginalRating { get; set; }
        public DateTime SubmittedAt { get; set; }
        public string ReturnNote { get; set; } = "";
        public DateTime? ReferredAt { get; set; }
        public string CommitteeView { get; set; } = "";
        public string? Recommendation { get; set; }
        public int? ProposedRating { get; set; }
        public DateTime? RecommendedAt { get; set; }
        public int? MinutesId { get; set; }
        public int? DecidedRating { get; set; }
        public DateTime? DecidedAt { get; set; }
        public DateTime? NotifiedAt { get; set; }
    }

    private static async Task<Row> Load(SqlConnection db, int gid, IDbTransaction? tx) =>
        await db.QuerySingleOrDefaultAsync<Row>("SELECT * FROM dbo.Grievances WHERE Id = @gid", new { gid }, tx) ?? throw NotFound("الطلب غير موجود.");

    /// <summary>مهلة التظلم: من تاريخ الإبلاغ حتى يوم العمل الثلاثين (AC-19).</summary>
    public static async Task<(bool Open, DateOnly? Until, int? DaysLeft)> Window(SqlConnection db, int recordId, IDbTransaction? tx)
    {
        var notified = await db.ExecuteScalarAsync<DateTime?>("SELECT NotifiedAt FROM dbo.YearendReviews WHERE CycleEmployeeId = @recordId", new { recordId }, tx);
        if (notified is not DateTime n) return (false, null, null);
        var holidays = await WorkDays.Holidays(db, tx);
        var start = DateOnly.FromDateTime(n.AddHours(3));
        var until = WorkDays.Add(start, WindowWorkDays, holidays);
        var today = AppClock.Today;
        return (today <= until, until, today <= until ? WorkDays.Between(today, until, holidays) : 0);
    }

    private static async Task<(int Role, string? MyRole)> CommitteeRole(SqlConnection db, int cycleId, int userId, IDbTransaction? tx)
    {
        var role = await db.ExecuteScalarAsync<string?>("SELECT [Role] FROM dbo.GrievanceCommittee WHERE CycleId = @cycleId AND UserId = @userId", new { cycleId, userId }, tx);
        return (role is null ? 0 : 1, role);
    }

    /// <summary>BR-ROL-04: يُستبعد من النظر المدير المباشر للموظف ومديره، والموظف نفسه.</summary>
    private static async Task<bool> Conflicted(SqlConnection db, Session me, RecordRow r, IDbTransaction? tx)
    {
        if (me.EmployeeId is not int self) return false;
        if (self == r.EmployeeId || self == r.ManagerId) return true;
        var nl = r.ManagerId is int m ? await db.ExecuteScalarAsync<int?>("SELECT ManagerId FROM dbo.Employees WHERE Id = @m", new { m }, tx) : null;
        return nl == self;
    }

    private static async Task<(RecordRow R, bool Hr, string? Committee, bool Ceo)> Access(SqlConnection db, Session me, Row g, IDbTransaction? tx)
    {
        var r = await Planning.LoadRecord(db, g.CycleEmployeeId, tx);
        var hr = me.Has(Hr) && me.EmployeeId != r.EmployeeId;
        var (_, role) = await CommitteeRole(db, r.CycleId, me.UserId, tx);
        var committee = role is not null && g.State is not ("submitted" or "returned") && !await Conflicted(db, me, r, tx) ? role : null;
        var ceo = me.Has("ceo") && g.MinutesId is not null;
        if (!(hr || committee is not null || ceo || me.EmployeeId == r.EmployeeId)) throw Forbidden("طلبات التظلم يراها مقدّمها والموارد البشرية واللجنة المحالة إليها فقط (BR-ROL-04).");
        return (r, hr, committee, ceo);
    }

    /// <summary>عناصر التقييم التي يجوز التظلم عليها: الأهداف أو المعايير، والجدارات.</summary>
    private static async Task<List<(string Type, int Key, string Title)>> Choices(SqlConnection db, RecordRow r, IDbTransaction? tx)
    {
        var t = await Yearend.LoadTemplate(db, r, tx);
        var list = t.Items.Where(i => i.ItemType is "goal" or "standard").Select(i => (i.ItemType, i.ItemKey, i.Title)).ToList();
        list.AddRange(t.Items.Where(i => i.ItemType == "element").GroupBy(i => (i.CompetencyId!.Value, i.CompetencyName ?? "")).Select(g => ("competency", g.Key.Item1, g.Key.Item2)));
        return list;
    }

    public static void Map(RouteGroupBuilder api)
    {
        // US-31: تقديم الطلب أو استكماله بعد إعادته
        api.MapPut("/planning/records/{id:int}/grievance", async (HttpContext ctx, int id, GrievanceReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var r = await Planning.LoadRecord(db, id, tx);
            if (me.EmployeeId != r.EmployeeId) throw Forbidden("يقدّم التظلم الموظف نفسه.");
            var final = await db.ExecuteScalarAsync<int?>("SELECT FinalRating FROM dbo.YearendReviews WHERE CycleEmployeeId = @id AND NotifiedAt IS NOT NULL", new { id }, tx)
                ?? throw Bad("التظلم متاح على النتيجة النهائية بعد إبلاغك بها (BR-GRV-01).");
            var existing = await db.QuerySingleOrDefaultAsync<Row>("SELECT * FROM dbo.Grievances WHERE CycleEmployeeId = @id", new { id }, tx);
            var (open, until, _) = await Window(db, id, tx);
            if (existing is null && !open) throw Bad($"انتهت مهلة التظلم في {until:yyyy-MM-dd} (30 يوم عمل من الإبلاغ — BR-GRV-01).");
            if (existing is not null && existing.State != "returned") throw Bad("لك طلب تظلم واحد في الدورة، وقد قدّمته.");

            var choices = await Choices(db, r, tx);
            var items = (req.Items ?? []).Where(i => choices.Any(c => c.Type == i.ItemType && c.Key == i.ItemKey)).GroupBy(i => (i.ItemType, i.ItemKey)).Select(g => g.First()).ToList();
            var issues = new List<Issue>();
            if (items.Count == 0) issues.Add(new("BR-GRV-02", "حدّد عنصراً واحداً على الأقل محل التظلم.", true));
            foreach (var i in items.Where(i => string.IsNullOrWhiteSpace(i.Justification)))
                issues.Add(new("BR-GRV-02", $"اكتب مبرر العنصر: {choices.First(c => c.Type == i.ItemType && c.Key == i.ItemKey).Title}", true));
            var hadFiles = existing is not null && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.GrievanceAttachments WHERE GrievanceId = @g", new { g = existing.Id }, tx) > 0;
            if (!hadFiles && (req.Attachments ?? []).Count == 0 && items.All(i => string.IsNullOrWhiteSpace(i.Example)))
                issues.Add(new("BR-GRV-02", "أرفق دليلاً واحداً على الأقل أو اكتب مثالاً.", true));
            if (!req.Declaration) issues.Add(new("BR-GRV-02", "أقرّ بوجود خطأ واضح وصريح في التقييم.", true));
            if (issues.Count > 0) throw new RuleException(issues);

            var now = AppClock.UtcNow;
            int gid;
            if (existing is null)
                gid = await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.Grievances (CycleEmployeeId, [State], Declaration, OriginalRating, SubmittedAt) OUTPUT INSERTED.Id
 VALUES (@id, 'submitted', 1, @final, @now)", new { id, final, now }, tx);
            else
            {
                gid = existing.Id;
                await db.ExecuteAsync("UPDATE dbo.Grievances SET [State] = 'submitted', Declaration = 1, SubmittedAt = @now WHERE Id = @gid", new { gid, now }, tx);
                await db.ExecuteAsync("DELETE FROM dbo.GrievanceItems WHERE GrievanceId = @gid", new { gid }, tx);
            }
            foreach (var i in items)
                await db.ExecuteAsync("INSERT INTO dbo.GrievanceItems (GrievanceId, ItemType, ItemKey, Title, Justification, Example) VALUES (@gid, @t, @k, @title, @j, @e)",
                    new { gid, t = i.ItemType, k = i.ItemKey, title = choices.First(c => c.Type == i.ItemType && c.Key == i.ItemKey).Title, j = i.Justification!.Trim(), e = (i.Example ?? "").Trim() }, tx);
            foreach (var a in req.Attachments ?? [])
            {
                var name = Path.GetFileName((a.FileName ?? "").Trim());
                if (name == "" || !Types.TryGetValue(Path.GetExtension(name), out var type)) throw Bad($"نوع المرفق «{name}» غير مسموح.");
                byte[] bytes;
                try { bytes = Convert.FromBase64String(a.Base64 ?? ""); } catch (FormatException) { throw Bad($"تعذّرت قراءة المرفق «{name}»."); }
                if (bytes.Length == 0 || bytes.Length > 5 * 1024 * 1024) throw Bad($"حجم المرفق «{name}» يتجاوز 5 ميجابايت أو فارغ.");
                await db.ExecuteAsync("INSERT INTO dbo.GrievanceAttachments (GrievanceId, FileName, ContentType, SizeBytes, Content, UploadedAt) VALUES (@gid, @name, @type, @s, @c, @now)",
                    new { gid, name, type, s = bytes.Length, c = bytes, now }, tx);
            }
            await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, Note, At) VALUES (@id, 'grievance', 'submit', @from, 'submitted', @u, N'', @now)",
                new { id, from = existing?.State ?? "none", u = me.UserId, now }, tx);
            await Audit(db, tx, me, existing is null ? "تقديم طلب تظلم (US-31)" : "استكمال طلب التظلم", "grievance", gid, await Planning.EmployeeName(db, r.EmployeeId, tx), after: items);
            await LowPerf.ToSpecialists(db, tx, "NT-GRVS", r);
            await tx.CommitAsync();
            return Results.Ok(new { id = gid });
        });

        // قائمة الطلبات: الموارد البشرية كلها، واللجنة المحال إليها فقط بلا تعارض، والرئيس التنفيذي ما في المحاضر
        api.MapGet("/grievances/{cycleId:int}", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var rows = (await db.QueryAsync<ListRow>(@"SELECT g.Id, g.CycleEmployeeId, g.[State], g.OriginalRating, g.SubmittedAt, g.Recommendation, g.ProposedRating, g.DecidedRating, g.DecidedAt, g.MinutesId,
 r.EmployeeId, r.ManagerId, e.FullName, e.JobTitle, e.ExecDeptId, (SELECT COUNT(*) FROM dbo.GrievanceItems i WHERE i.GrievanceId = g.Id) AS Items
 FROM dbo.Grievances g JOIN dbo.CycleEmployees r ON r.Id = g.CycleEmployeeId JOIN dbo.Employees e ON e.Id = r.EmployeeId WHERE r.CycleId = @cycleId ORDER BY g.SubmittedAt", new { cycleId })).ToList();
            var (_, role) = await CommitteeRole(db, cycleId, me.UserId, null);
            var visible = new List<ListRow>();
            foreach (var x in rows)
            {
                if (x.EmployeeId == me.EmployeeId) continue;
                var r = new RecordRow { EmployeeId = x.EmployeeId, ManagerId = x.ManagerId };
                if ((me.Has(Hr)) || (role is not null && x.State is not ("submitted" or "returned") && !await Conflicted(db, me, r, null)) || (me.Has("ceo") && x.MinutesId is not null))
                    visible.Add(x);
            }
            var minutes = await db.QueryAsync("SELECT Id, [State], SubmittedAt, ApprovedAt FROM dbo.GrievanceMinutes WHERE CycleId = @cycleId ORDER BY Id DESC", new { cycleId });
            var pub = await db.ExecuteScalarAsync<DateTime?>("SELECT PublishedEmployeesAt FROM dbo.CycleRelease WHERE CycleId = @cycleId", new { cycleId });
            var holidays = await WorkDays.Holidays(db);
            DateOnly? intakeEnd = pub is DateTime p ? WorkDays.Add(DateOnly.FromDateTime(p.AddHours(3)), WindowWorkDays, holidays) : null;
            DateOnly? minutesDue = intakeEnd is DateOnly ie ? WorkDays.Add(ie, MinutesWorkDays, holidays) : null;
            return Results.Ok(new
            {
                rows = visible, minutes, intakeEnd, minutesDue, committeeRole = role,
                committee = await db.QueryAsync("SELECT c.UserId, c.[Role], u.DisplayName AS Name FROM dbo.GrievanceCommittee c JOIN dbo.Users u ON u.Id = c.UserId WHERE c.CycleId = @cycleId", new { cycleId }),
                can = new { committee = me.Has("specialist"), minutes = role is "secretary" or "chair" && visible.Any(v => v.State == "recommended") },
            });
        });

        api.MapPut("/grievances/{cycleId:int}/committee", async (HttpContext ctx, int cycleId, CommitteeReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            var members = (req.Members ?? []).GroupBy(m => m.UserId).Select(g => g.First()).ToList();
            if (members.Any(m => m.Role is not ("chair" or "member" or "secretary"))) throw Bad("الدور غير صحيح.");
            if (!members.Any(m => m.Role == "chair") || !members.Any(m => m.Role == "secretary")) throw Bad("للجنة رئيس وأمين.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            await db.ExecuteAsync("DELETE FROM dbo.GrievanceCommittee WHERE CycleId = @cycleId", new { cycleId }, tx);
            foreach (var m in members) await db.ExecuteAsync("INSERT INTO dbo.GrievanceCommittee (CycleId, UserId, [Role]) VALUES (@cycleId, @u, @r)", new { cycleId, u = m.UserId, r = m.Role }, tx);
            await Audit(db, tx, me, "تشكيل لجنة التظلمات", "cycle", cycleId, after: members);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        api.MapGet("/grievances/item/{gid:int}", async (HttpContext ctx, int gid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var g = await Load(db, gid, null);
            var (r, hr, committee, ceo) = await Access(db, me, g, null);
            var employee = await db.QuerySingleAsync("SELECT e.FullName, e.EmployeeNo, e.JobTitle, m.FullName AS ManagerName FROM dbo.Employees e LEFT JOIN dbo.Employees m ON m.Id = @mgr WHERE e.Id = @emp", new { emp = r.EmployeeId, mgr = r.ManagerId });
            var items = await db.QueryAsync("SELECT ItemType, ItemKey, Title, Justification, Example FROM dbo.GrievanceItems WHERE GrievanceId = @gid ORDER BY Id", new { gid });
            var files = await db.QueryAsync("SELECT Id, FileName, SizeBytes FROM dbo.GrievanceAttachments WHERE GrievanceId = @gid ORDER BY Id", new { gid });
            var insider = hr || committee is not null || ceo;
            var notes = insider ? await db.QueryAsync("SELECT n.Id, n.Kind, n.NoteDate, n.[Text], u.DisplayName AS Author FROM dbo.GrievanceNotes n JOIN dbo.Users u ON u.Id = n.AuthorUserId WHERE n.GrievanceId = @gid ORDER BY n.NoteDate, n.Id", new { gid }) : null;
            var result = insider ? await db.QuerySingleOrDefaultAsync("SELECT Score, Rating AS Preliminary, CalibratedRating, CalibReason, FinalRating FROM dbo.YearendReviews WHERE CycleEmployeeId = @id", new { id = r.Id }) : null;
            var mine = me.EmployeeId == r.EmployeeId;
            return Results.Ok(new
            {
                grievance = new
                {
                    g.Id, g.CycleEmployeeId, g.State, g.OriginalRating, g.SubmittedAt, g.ReturnNote, g.ReferredAt, g.DecidedRating, g.DecidedAt, g.NotifiedAt,
                    committeeView = insider ? g.CommitteeView : null, recommendation = insider ? g.Recommendation : null, proposedRating = insider ? g.ProposedRating : null, g.MinutesId,
                },
                employee, items, files, notes, result, committeeRole = committee,
                can = new
                {
                    check = hr && me.Has("specialist") && g.State == "submitted",
                    note = committee is not null && g.State is "referred" or "recommended",
                    recommend = committee is "chair" or "secretary" && g.State is "referred" or "recommended",
                    edit = mine && g.State == "returned",
                },
            });
        });

        api.MapGet("/grievances/attachments/{aid:int}", async (HttpContext ctx, int aid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var a = await db.QuerySingleOrDefaultAsync<(int GrievanceId, string FileName, string ContentType, byte[] Content)>("SELECT GrievanceId, FileName, ContentType, Content FROM dbo.GrievanceAttachments WHERE Id = @aid", new { aid });
            if (a.Content is null) throw NotFound("المرفق غير موجود.");
            await Access(db, me, await Load(db, a.GrievanceId, null), null);
            return Results.File(a.Content, a.ContentType, a.FileName);
        });

        // US-32: التحقق من الاكتمال، فالإحالة للجنة أو الإعادة للموظف
        api.MapPost("/grievances/item/{gid:int}/check", async (HttpContext ctx, int gid, GrvCheckReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var g = await Load(db, gid, tx);
            var (r, _, _, _) = await Access(db, me, g, tx);
            if (g.State != "submitted") throw Bad("الطلب ليس بانتظار التحقق.");
            var note = Clean(req.Note);
            var to = req.Decision switch { "refer" => "referred", "return" => "returned", _ => throw Bad("اختر الإحالة أو الإعادة.") };
            if (to == "returned" && note == "") throw Bad("اكتب ما يلزم استكماله.");
            await db.ExecuteAsync(@"UPDATE dbo.Grievances SET [State] = @to, ReturnNote = CASE WHEN @to = 'returned' THEN @note ELSE ReturnNote END,
 ReferredBy = CASE WHEN @to = 'referred' THEN @u ELSE ReferredBy END, ReferredAt = CASE WHEN @to = 'referred' THEN @now ELSE ReferredAt END WHERE Id = @gid",
                new { to, note, u = me.UserId, now = AppClock.UtcNow, gid }, tx);
            await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, Note, At) VALUES (@id, 'grievance', @a, 'submitted', @to, @u, @note, @now)",
                new { id = r.Id, a = req.Decision, to, u = me.UserId, note, now = AppClock.UtcNow }, tx);
            var name = await Planning.EmployeeName(db, r.EmployeeId, tx);
            await Audit(db, tx, me, to == "referred" ? "إحالة طلب التظلم للجنة" : "إعادة طلب التظلم للاستكمال", "grievance", gid, name, reason: note);
            if (to == "returned") await Notify.Planning(db, tx, "NT-GRVR", r, r.EmployeeId, new() { ["note"] = note });
            else
                foreach (var e in await db.QueryAsync<int>("SELECT u.EmployeeId FROM dbo.GrievanceCommittee c JOIN dbo.Users u ON u.Id = c.UserId WHERE c.CycleId = @c AND u.EmployeeId IS NOT NULL AND u.EmployeeId NOT IN (@emp, @mgr)",
                             new { c = r.CycleId, emp = r.EmployeeId, mgr = r.ManagerId ?? 0 }, tx))
                    await Notify.Send(db, tx, "NT-GRVC", e, null, new() { ["employee"] = name }, $"grvc-{gid}-{e}");
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // US-33: الاجتماعات والمقابلات والمرئيات
        api.MapPost("/grievances/item/{gid:int}/notes", async (HttpContext ctx, int gid, GrvNoteReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var g = await Load(db, gid, null);
            var (_, _, committee, _) = await Access(db, me, g, null);
            if (committee is null || g.State is not ("referred" or "recommended")) throw Forbidden("تسجّل اللجنة المحال إليها.");
            var text = (req.Text ?? "").Trim();
            if (text == "" || req.Date is null || req.Kind is not ("meeting" or "interview" or "note")) throw Bad("حدّد النوع والتاريخ واكتب النص.");
            await db.ExecuteAsync("INSERT INTO dbo.GrievanceNotes (GrievanceId, Kind, NoteDate, [Text], AuthorUserId, CreatedAt) VALUES (@gid, @k, @d, @text, @u, @now)",
                new { gid, k = req.Kind, d = req.Date.Value.Date, text, u = me.UserId, now = AppClock.UtcNow });
            return Results.NoContent();
        });

        // توصية اللجنة لكل طلب: رفض، أو قبول مع التقييم المقترح (والقيد مفروض — BR-CAL-11)
        api.MapPost("/grievances/item/{gid:int}/recommend", async (HttpContext ctx, int gid, GrvRecommendReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var g = await Load(db, gid, tx);
            var (r, _, committee, _) = await Access(db, me, g, tx);
            if (committee is not ("chair" or "secretary") || g.State is not ("referred" or "recommended")) throw Forbidden("يسجّل التوصية رئيس اللجنة أو أمينها.");
            var view = (req.View ?? "").Trim();
            if (view == "") throw Bad("سجّل مرئيات اللجنة.");
            int? proposed = null;
            if (req.Recommendation == "accept")
            {
                if (req.ProposedRating is not int p || p < 1 || p > 5 || p == g.OriginalRating) throw Bad("حدّد التقييم المقترح (يختلف عن النتيجة الحالية).");
                var (cap, why) = Yearend.CapFor(r);
                if (cap is int c && p > c) throw Bad($"القيد مفروض في التظلم: {why} (BR-CAL-11).");
                proposed = p;
            }
            else if (req.Recommendation != "reject") throw Bad("اختر التوصية.");
            await db.ExecuteAsync(@"UPDATE dbo.Grievances SET [State] = 'recommended', CommitteeView = @view, Recommendation = @rec, ProposedRating = @proposed, RecommendedBy = @u, RecommendedAt = @now WHERE Id = @gid",
                new { view, rec = req.Recommendation, proposed, u = me.UserId, now = AppClock.UtcNow, gid }, tx);
            await Audit(db, tx, me, "توصية لجنة التظلمات", "grievance", gid, await Planning.EmployeeName(db, r.EmployeeId, tx), after: new { req.Recommendation, proposed, view });
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // توليد المحضر ورفعه للرئيس التنفيذي، مع أثر القبول على مقاعد الوحدات (BR-GRV-05)
        api.MapPost("/grievances/{cycleId:int}/minutes", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var (_, role) = await CommitteeRole(db, cycleId, me.UserId, null);
            if (role is not ("secretary" or "chair")) throw Forbidden("يولّد المحضر أمين اللجنة أو رئيسها.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var list = (await db.QueryAsync<Row>(@"SELECT g.* FROM dbo.Grievances g JOIN dbo.CycleEmployees r ON r.Id = g.CycleEmployeeId WHERE r.CycleId = @cycleId AND g.[State] = 'recommended'", new { cycleId }, tx)).ToList();
            if (list.Count == 0) throw Bad("لا توصيات جاهزة للمحضر.");
            var members = await Calibration.Members(db, cycleId, tx);
            var model = await db.QuerySingleAsync<Calibration.Model>("SELECT Max5Pct, Max4Pct, Max12Pct, ModelJustification AS Justification, ModelState AS State FROM dbo.CycleSettings WHERE CycleId = @cycleId", new { cycleId }, tx);
            var units = (await db.QueryAsync<(int Id, string Name, int Extra4, int Extra5)>("SELECT Id, Name, Extra4, Extra5 FROM dbo.CalUnits WHERE CycleId = @cycleId", new { cycleId }, tx)).ToDictionary(x => x.Id);
            var accepted = list.Where(x => x.Recommendation == "accept").ToDictionary(x => x.CycleEmployeeId, x => x.ProposedRating!.Value);
            var requests = new List<object>();
            foreach (var x in list)
            {
                var m = members.FirstOrDefault(y => y.Id == x.CycleEmployeeId);
                var items = await db.QueryAsync<string>("SELECT Title FROM dbo.GrievanceItems WHERE GrievanceId = @g", new { g = x.Id }, tx);
                object? impact = null;
                if (x.Recommendation == "accept" && m?.UnitId is int uid && units.TryGetValue(uid, out var u))
                {
                    var ms = members.Where(y => y.UnitId == uid).ToList();
                    var seats = Calibration.SeatsFor(ms, model, u.Extra4, u.Extra5);
                    var after = ms.Where(y => y.Counted).Select(y => accepted.TryGetValue(y.Id, out var nr) ? nr : y.FinalRating ?? y.Effective).ToList();
                    impact = new { unit = u.Name, seats.Seats5, seats.Seats4, used5 = after.Count(v => v == 5), used4 = after.Count(v => v == 4), counted = m.Counted };
                }
                requests.Add(new { x.Id, employee = m?.FullName ?? await Planning.EmployeeName(db, (await Planning.LoadRecord(db, x.CycleEmployeeId, tx)).EmployeeId, tx), items, x.OriginalRating, x.Recommendation, x.ProposedRating, view = x.CommitteeView, impact });
            }
            var content = JsonSerializer.Serialize(new { cycleId, generatedAt = AppClock.UtcNow, by = me.DisplayName, requests }, Json);
            var mid = await db.ExecuteScalarAsync<int>("INSERT INTO dbo.GrievanceMinutes (CycleId, [State], Content, SubmittedBy, SubmittedAt) OUTPUT INSERTED.Id VALUES (@cycleId, 'submitted', @content, @u, @now)",
                new { cycleId, content, u = me.UserId, now = AppClock.UtcNow }, tx);
            await db.ExecuteAsync("UPDATE dbo.Grievances SET [State] = 'in_minutes', MinutesId = @mid WHERE Id IN @ids", new { mid, ids = list.Select(x => x.Id) }, tx);
            foreach (var e in await db.QueryAsync<int>("SELECT u.EmployeeId FROM dbo.Users u JOIN dbo.UserRoles ur ON ur.UserId = u.Id WHERE ur.RoleCode = 'ceo' AND u.EmployeeId IS NOT NULL", transaction: tx))
                await Notify.Send(db, tx, "NT-GRVM", e, null, new() { ["count"] = list.Count.ToString() }, $"grvm-{mid}-{e}");
            await Audit(db, tx, me, "رفع محضر لجنة التظلمات للرئيس التنفيذي", "grievance_minutes", mid, after: content);
            await tx.CommitAsync();
            return Results.Ok(new { id = mid });
        });

        api.MapGet("/grievances/minutes/{mid:int}", async (HttpContext ctx, int mid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var m = await db.QuerySingleOrDefaultAsync<(int CycleId, string State, string Content, DateTime SubmittedAt, DateTime? ApprovedAt)>("SELECT CycleId, [State], Content, SubmittedAt, ApprovedAt FROM dbo.GrievanceMinutes WHERE Id = @mid", new { mid });
            if (m.Content is null) throw NotFound("المحضر غير موجود.");
            var (_, role) = await CommitteeRole(db, m.CycleId, me.UserId, null);
            if (!me.Has([.. Hr, "ceo"]) && role is null) throw Forbidden();
            return Results.Ok(new { id = mid, m.State, m.SubmittedAt, m.ApprovedAt, content = JsonSerializer.Deserialize<object>(m.Content), can = new { approve = me.Has("ceo") && m.State == "submitted" } });
        });

        // US-34: اعتماد المحضر، فتُحدَّث النتيجة آلياً ويُبلَّغ الموظف ومديره معاً
        api.MapPost("/grievances/minutes/{mid:int}/approve", async (HttpContext ctx, int mid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "ceo");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var cycleId = await db.ExecuteScalarAsync<int?>("SELECT CycleId FROM dbo.GrievanceMinutes WHERE Id = @mid AND [State] = 'submitted'", new { mid }, tx) ?? throw Bad("المحضر غير موجود أو معتمد.");
            var cycle = await db.ExecuteScalarAsync<string>("SELECT Name FROM dbo.Cycles WHERE Id = @cycleId", new { cycleId }, tx) ?? "";
            var now = AppClock.UtcNow;
            var list = (await db.QueryAsync<Row>("SELECT * FROM dbo.Grievances WHERE MinutesId = @mid", new { mid }, tx)).ToList();
            foreach (var g in list)
            {
                var accept = g.Recommendation == "accept";
                var rating = accept ? g.ProposedRating!.Value : g.OriginalRating;
                if (accept)
                    await db.ExecuteAsync("UPDATE dbo.YearendReviews SET FinalRating = @rating, GrievanceRating = @rating, GrievanceAt = @now WHERE CycleEmployeeId = @id", new { rating, now, id = g.CycleEmployeeId }, tx);
                await db.ExecuteAsync("UPDATE dbo.Grievances SET [State] = @s, DecidedRating = @rating, DecidedAt = @now, NotifiedAt = @now WHERE Id = @id", new { s = accept ? "accepted" : "rejected", rating, now, id = g.Id }, tx);
                var r = await Planning.LoadRecord(db, g.CycleEmployeeId, tx);
                await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, Note, At) VALUES (@id, 'grievance', 'decide', 'in_minutes', @s, @u, @note, @now)",
                    new { id = r.Id, s = accept ? "accepted" : "rejected", u = me.UserId, note = accept ? $"{g.OriginalRating} ← {rating}" : "", now }, tx);
                var vars = new Dictionary<string, string> { ["decision"] = accept ? $"قُبل التظلم وعُدّلت النتيجة النهائية إلى {rating}" : "رُفض التظلم وتبقى النتيجة النهائية", ["cycle"] = cycle };
                await Notify.Planning(db, tx, "NT-GRVD", r, r.EmployeeId, vars);
                await Notify.ToManager(db, tx, "NT-GRVD", r, vars);
                if (accept && rating <= 2) await LowPerf.OpenIfNone(db, tx, r, "final", rating);
            }
            await db.ExecuteAsync("UPDATE dbo.GrievanceMinutes SET [State] = 'approved', ApprovedBy = @u, ApprovedAt = @now WHERE Id = @mid", new { u = me.UserId, now, mid }, tx);
            await Audit(db, tx, me, "اعتماد محضر لجنة التظلمات (US-34)", "grievance_minutes", mid, after: list.Select(g => new { g.Id, g.Recommendation, g.ProposedRating }));
            await tx.CommitAsync();
            return Results.Ok(new { decided = list.Count, accepted = list.Count(g => g.Recommendation == "accept") });
        });

        // BR-GRV-06: حركة تصحيحية لنظام الرواتب
        api.MapGet("/release/{cycleId:int}/payroll-corrections", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            await Me(ctx, db, Hr);
            var rows = await db.QueryAsync<CorrRow>(@"SELECT e.EmployeeNo, e.FullName, g.OriginalRating AS Previous, v.FinalRating AS Corrected, w.BonusPct AS Bonus, w.RaisePct AS Raise, v.GrievanceAt AS DecidedAt
 FROM dbo.Grievances g JOIN dbo.CycleEmployees r ON r.Id = g.CycleEmployeeId JOIN dbo.Employees e ON e.Id = r.EmployeeId JOIN dbo.YearendReviews v ON v.CycleEmployeeId = r.Id
 LEFT JOIN dbo.ReleaseRewards w ON w.CycleId = r.CycleId AND w.Rating = v.FinalRating WHERE r.CycleId = @cycleId AND g.[State] = 'accepted' ORDER BY e.EmployeeNo", new { cycleId });
            var bytes = Xlsx.Write("حركة تصحيحية بعد التظلم", ["الرقم الوظيفي", "الاسم", "النتيجة السابقة", "النتيجة المصححة", "نسبة المكافأة %", "نسبة العلاوة %", "تاريخ القرار"],
                rows.Select(x => (IReadOnlyList<object?>)new object?[] { x.EmployeeNo, x.FullName, x.Previous, x.Corrected, x.Bonus, x.Raise, x.DecidedAt?.AddHours(3) }), [14, 28, 14, 14, 14, 14, 14]);
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "payroll-corrections.xlsx");
        });
    }

    /// <summary>ما يُعرض مع نموذج السجل للموظف: إتاحة التظلم ومهلته وطلبه.</summary>
    public static async Task<object?> Info(SqlConnection db, Session me, RecordRow r)
    {
        if (me.EmployeeId != r.EmployeeId) return null;
        var g = await db.QuerySingleOrDefaultAsync<Row>("SELECT * FROM dbo.Grievances WHERE CycleEmployeeId = @id", new { id = r.Id });
        var (open, until, left) = await Window(db, r.Id, null);
        if (until is null) return null;
        var choices = await Choices(db, r, null);
        return new
        {
            available = open && g is null, editable = g?.State == "returned", until, daysLeft = left, grievanceId = g?.Id, state = g?.State, returnNote = g?.ReturnNote,
            decidedRating = g?.DecidedRating, decidedAt = g?.DecidedAt,
            choices = choices.Select(c => new { itemType = c.Type, itemKey = c.Key, title = c.Title }),
        };
    }

    public sealed class ListRow
    {
        public int Id { get; set; }
        public int CycleEmployeeId { get; set; }
        public string State { get; set; } = "";
        public int OriginalRating { get; set; }
        public DateTime SubmittedAt { get; set; }
        public string? Recommendation { get; set; }
        public int? ProposedRating { get; set; }
        public int? DecidedRating { get; set; }
        public DateTime? DecidedAt { get; set; }
        public int? MinutesId { get; set; }
        public int EmployeeId { get; set; }
        public int? ManagerId { get; set; }
        public string FullName { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public int? ExecDeptId { get; set; }
        public int Items { get; set; }
    }

    public sealed class CorrRow
    {
        public string EmployeeNo { get; set; } = "";
        public string FullName { get; set; } = "";
        public int Previous { get; set; }
        public int? Corrected { get; set; }
        public decimal? Bonus { get; set; }
        public decimal? Raise { get; set; }
        public DateTime? DecidedAt { get; set; }
    }

    /// <summary>BR-GRV-03: تنبيه اللجنة قبل انتهاء مهلة المحضر بيومي عمل.</summary>
    public static async Task<int> Reminders(SqlConnection db)
    {
        var n = 0;
        var holidays = await WorkDays.Holidays(db);
        foreach (var (cycleId, pub) in await db.QueryAsync<(int, DateTime)>("SELECT CycleId, PublishedEmployeesAt FROM dbo.CycleRelease WHERE PublishedEmployeesAt IS NOT NULL"))
        {
            var due = WorkDays.Add(WorkDays.Add(DateOnly.FromDateTime(pub.AddHours(3)), WindowWorkDays, holidays), MinutesWorkDays, holidays);
            var today = AppClock.Today;
            if (today > due || WorkDays.Between(today, due, holidays) > 2) continue;
            if (await db.ExecuteScalarAsync<int>(@"SELECT COUNT(*) FROM dbo.Grievances g JOIN dbo.CycleEmployees r ON r.Id = g.CycleEmployeeId WHERE r.CycleId = @cycleId AND g.[State] IN ('referred', 'recommended')", new { cycleId }) == 0) continue;
            foreach (var e in await db.QueryAsync<int>("SELECT u.EmployeeId FROM dbo.GrievanceCommittee c JOIN dbo.Users u ON u.Id = c.UserId WHERE c.CycleId = @cycleId AND c.[Role] IN ('chair', 'secretary') AND u.EmployeeId IS NOT NULL", new { cycleId }))
            {
                await Notify.Send(db, null, "NT-GRVX", e, null, new() { ["due"] = due.ToString("yyyy-MM-dd") }, $"grvx-{cycleId}-{due:yyyyMMdd}-{e}");
                n++;
            }
        }
        return n;
    }
}
