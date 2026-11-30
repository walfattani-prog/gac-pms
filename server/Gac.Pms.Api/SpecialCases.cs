using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

public record SpecialEventReq(string? Code, DateTime? StartDate, DateTime? EndDate, int? Days, string? DecisionNo, string? Note, string? NewManagerNo);
public record EquivalentReq(int Rating, string? DecisionNo, string? Note);
public record TaskDoneReq(string? Outcome);

/// <summary>
/// معالجة الحالات الخاصة (PR-11، القسم 6): يسجّل مختص إدارة الأداء الواقعة بقرار، فيطبّق النظام قاعدتها على الدورة ويفتح مهام المدير:
/// الإجازة المرضية (SC-05 وSC-06 سقف 2)، وتغيير الوظيفة (SC-04: ملخص المدير السابق ثم النقل ثم اجتماع مراجعة الأهداف)،
/// والإجازة المدفوعة الطويلة (SC-07: اجتماعان، وتعديل الأهداف باعتماد الموارد البشرية)، والإجازة بدون أجر والتفرغ (SC-08 وSC-11:
/// تقييم فقط إذا بلغ العمل الفعلي 6 أشهر، والاستحقاق نسبي)، والمعار (SC-09: التقييم المعادل من تقرير الجهة المستعيرة).
/// </summary>
public static class SpecialCases
{
    private static readonly string[] Hr = ["specialist", "hr_exec", "admin"];
    public const int MinWorkedDays = 182; // ستة أشهر

    private static readonly Dictionary<string, string> Names = new()
    {
        ["sick"] = "إجازة مرضية", ["SC-04"] = "تغيير الوظيفة", ["SC-07"] = "إجازة مدفوعة طويلة", ["SC-08"] = "إجازة بدون أجر",
        ["SC-09"] = "إعارة", ["SC-10"] = "استعارة", ["SC-11"] = "تفرغ للدراسة", ["SC-12"] = "متدرب", ["SC-14"] = "مسار قيادي خاص",
    };

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/planning/records/{id:int}/special-cases", async (HttpContext ctx, int id, SpecialEventReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            var code = req.Code is { } c && Names.ContainsKey(c) ? c : throw Bad("نوع الحالة غير معروف.");
            var decision = Clean(req.DecisionNo);
            if (decision == "") throw Bad("رقم القرار أو المرجع إلزامي (PR-11).");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var r = await Planning.LoadRecord(db, id, tx);
            var days = req.Days ?? (req.StartDate is DateTime s && req.EndDate is DateTime e ? (int)(e.Date - s.Date).TotalDays + 1 : null);
            if (code is "sick" or "SC-08" or "SC-11" && (days is null or <= 0)) throw Bad("حدّد المدة بالأيام أو تاريخي البداية والنهاية.");
            if (code == "SC-07" && (req.StartDate is null || req.EndDate is null)) throw Bad("حدّد تاريخي بداية الإجازة ونهايتها.");
            if (req.StartDate is DateTime a && req.EndDate is DateTime b && b < a) throw Bad("تاريخ النهاية قبل البداية.");
            int? newManager = null;
            if (code == "SC-04")
            {
                newManager = await db.ExecuteScalarAsync<int?>("SELECT Id FROM dbo.Employees WHERE EmployeeNo = @no AND IsActive = 1", new { no = Clean(req.NewManagerNo) }, tx)
                    ?? throw Bad("حدّد الرقم الوظيفي للمدير الجديد.");
                if (newManager == r.ManagerId || newManager == r.EmployeeId) throw Bad("المدير الجديد غير صحيح.");
            }
            var data = newManager is int nm ? JsonSerializer.Serialize(new { fromManagerId = r.ManagerId, toManagerId = nm }) : null;
            var eid = await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.SpecialCaseEvents (CycleEmployeeId, Code, StartDate, EndDate, [Days], DecisionNo, Note, Data, CreatedBy, CreatedAt)
 OUTPUT INSERTED.Id VALUES (@id, @code, @s, @e, @days, @decision, @note, @data, @u, @now)",
                new { id, code, s = req.StartDate?.Date, e = req.EndDate?.Date, days, decision, note = (req.Note ?? "").Trim(), data, u = me.UserId, now = AppClock.UtcNow }, tx);
            var name = await Planning.EmployeeName(db, r.EmployeeId, tx);
            var holidays = await WorkDays.Holidays(db, tx);

            switch (code)
            {
                case "sick":
                    await ApplySick(db, tx, r);
                    break;
                case "SC-04": // ملخص أداء إلزامي من المدير السابق قبل النقل
                    if (r.ManagerId is int old)
                        await AddTask(db, tx, r, old, "handover_summary", $"ملخص أداء إلزامي قبل نقل {name} لمدير جديد (SC-04)", WorkDays.Add(AppClock.Today, 5, holidays), eid);
                    else await Transfer(db, tx, r, newManager!.Value, eid, name, holidays);
                    await Flag(db, tx, r, "SC-04");
                    break;
                case "SC-07": // اجتماع رسمي قبل الإجازة وبعد العودة
                    if (r.ManagerId is int m7)
                    {
                        await AddTask(db, tx, r, m7, "pre_leave", $"اجتماع رسمي قبل الإجازة الطويلة لـ {name}: الإنجاز والجدارات والتحديات وتسليم المشاريع (SC-07)", DateOnly.FromDateTime(req.StartDate!.Value), eid);
                        await AddTask(db, tx, r, m7, "post_leave", $"اجتماع بعد عودة {name} من الإجازة الطويلة (SC-07)", WorkDays.Add(DateOnly.FromDateTime(req.EndDate!.Value), 1, holidays), eid);
                    }
                    await Flag(db, tx, r, "SC-07");
                    break;
                case "SC-08":
                case "SC-11":
                    await ApplyWorked(db, tx, r, code);
                    break;
                default:
                    await Flag(db, tx, r, code);
                    if (code is "SC-09" or "SC-10" or "SC-12")
                        await db.ExecuteAsync("UPDATE dbo.CycleEmployees SET ForcedExcluded = 1, RewardEligible = CASE WHEN @code = 'SC-12' THEN 'no' ELSE 'agreement' END WHERE Id = @id", new { code, id }, tx);
                    break;
            }
            await Audit(db, tx, me, $"تسجيل حالة خاصة: {Names[code]}", "special_case", eid, name, after: req);
            await tx.CommitAsync();
            return Results.Ok(new { id = eid });
        });

        api.MapPost("/special-cases/{eid:int}/cancel", async (HttpContext ctx, int eid, ReasonReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            var reason = Clean(req.Reason);
            if (reason == "") throw Bad("اكتب السبب.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var ev = await db.QuerySingleOrDefaultAsync<(int RecordId, string Code)>("SELECT CycleEmployeeId, Code FROM dbo.SpecialCaseEvents WHERE Id = @eid AND IsCancelled = 0", new { eid }, tx);
            if (ev.Code is null) throw NotFound("الواقعة غير موجودة.");
            await db.ExecuteAsync("UPDATE dbo.SpecialCaseEvents SET IsCancelled = 1 WHERE Id = @eid; UPDATE dbo.ManagerTasks SET DoneAt = @now, Outcome = N'أُلغيت الواقعة' WHERE EventId = @eid AND DoneAt IS NULL",
                new { eid, now = AppClock.UtcNow }, tx);
            var r = await Planning.LoadRecord(db, ev.RecordId, tx);
            if (ev.Code == "sick") await ApplySick(db, tx, r);
            if (ev.Code is "SC-08" or "SC-11") await ApplyWorked(db, tx, r, ev.Code);
            await Audit(db, tx, me, "إلغاء واقعة حالة خاصة", "special_case", eid, reason: reason);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // SC-09: التقييم المعادل من تقرير الأداء السنوي للجهة المستعيرة، بلا نموذج تخطيط
        api.MapPut("/planning/records/{id:int}/equivalent-rating", async (HttpContext ctx, int id, EquivalentReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            if (req.Rating is < 1 or > 5) throw Bad("التقييم من 1 إلى 5.");
            var decision = Clean(req.DecisionNo);
            if (decision == "") throw Bad("اذكر مرجع تقرير الجهة المستعيرة.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var r = await Planning.LoadRecord(db, id, tx);
            if (r.SpecialCase != "SC-09") throw Bad("التقييم المعادل للموظف المعار فقط (SC-09).");
            if (await db.ExecuteScalarAsync<string?>("SELECT [State] FROM dbo.CycleRelease WHERE CycleId = @c", new { c = r.CycleId }, tx) == "approved"
                && await db.ExecuteScalarAsync<DateTime?>("SELECT FinalApprovedAt FROM dbo.YearendReviews WHERE CycleEmployeeId = @id", new { id }, tx) is not null)
                throw Bad("اعتُمدت النتيجة وأُقفلت (BR-REL-03).");
            var now = AppClock.UtcNow;
            await db.ExecuteAsync(@"MERGE dbo.YearendReviews AS t USING (SELECT @id AS CycleEmployeeId) AS s ON t.CycleEmployeeId = s.CycleEmployeeId
 WHEN MATCHED THEN UPDATE SET Rating = @rating, CalcRating = @rating, FinalRating = @rating, [State] = 'approved', ApprovedBy = @u, ApprovedAt = @now, CapReason = @note, UpdatedAt = @now
 WHEN NOT MATCHED THEN INSERT (CycleEmployeeId, [State], PlanVersion, Rating, CalcRating, FinalRating, CapReason, ApprovedBy, ApprovedAt, CreatedAt, UpdatedAt)
 VALUES (@id, 'approved', 0, @rating, @rating, @rating, @note, @u, @now, @now, @now);",
                new { id, rating = req.Rating, note = $"SC-09: تقييم معادل — {decision}", u = me.UserId, now }, tx);
            await Audit(db, tx, me, "إدخال التقييم المعادل للموظف المعار (SC-09)", "yearend", id, await Planning.EmployeeName(db, r.EmployeeId, tx), after: req);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // مهام المدير: المفتوحة لي (ومن أنوب عنه)
        api.MapGet("/tasks", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var acting = await ActingFor(db, me);
            if (acting.Count == 0) return Results.Ok(Array.Empty<object>());
            return Results.Ok(await db.QueryAsync(@"SELECT t.Id, t.CycleEmployeeId, t.Kind, t.Title, t.DueDate, t.CreatedAt, e.FullName AS EmployeeName FROM dbo.ManagerTasks t
 JOIN dbo.CycleEmployees r ON r.Id = t.CycleEmployeeId JOIN dbo.Employees e ON e.Id = r.EmployeeId WHERE t.AssigneeId IN @acting AND t.DoneAt IS NULL ORDER BY t.DueDate, t.Id", new { acting }));
        });

        api.MapPost("/tasks/{tid:int}/done", async (HttpContext ctx, int tid, TaskDoneReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var t = await db.QuerySingleOrDefaultAsync<(int RecordId, int AssigneeId, string Kind, int? EventId, DateTime? DoneAt)>(
                "SELECT CycleEmployeeId, AssigneeId, Kind, EventId, DoneAt FROM dbo.ManagerTasks WHERE Id = @tid", new { tid }, tx);
            if (t.Kind is null) throw NotFound("المهمة غير موجودة.");
            if (t.DoneAt is not null) throw Bad("أُنجزت المهمة.");
            var acting = await ActingFor(db, me, tx);
            // ملخص الأداء يكتبه المدير السابق، فإن غاب جمعه الجديد من الأطراف المعنية ويسجّله المختص
            if (!acting.Contains(t.AssigneeId) && !me.Has("specialist")) throw Forbidden();
            var outcome = (req.Outcome ?? "").Trim();
            if (outcome == "") throw Bad(t.Kind == "handover_summary" ? "ملخص الأداء إلزامي قبل النقل (SC-04)." : "اكتب ما تم في الاجتماع.");
            await db.ExecuteAsync("UPDATE dbo.ManagerTasks SET DoneAt = @now, DoneBy = @u, Outcome = @outcome WHERE Id = @tid", new { now = AppClock.UtcNow, u = me.UserId, outcome, tid }, tx);
            var r = await Planning.LoadRecord(db, t.RecordId, tx);
            var name = await Planning.EmployeeName(db, r.EmployeeId, tx);
            if (t.Kind == "handover_summary" && t.EventId is int ev)
            {
                var data = await db.ExecuteScalarAsync<string>("SELECT Data FROM dbo.SpecialCaseEvents WHERE Id = @ev", new { ev }, tx);
                var to = JsonDocument.Parse(data!).RootElement.GetProperty("toManagerId").GetInt32();
                await db.ExecuteAsync("INSERT INTO dbo.RecordComments (CycleEmployeeId, Kind, AuthorUserId, AuthorEmployeeId, [Text]) VALUES (@id, 'note', @u, @e, @text)",
                    new { id = r.Id, u = me.UserId, e = me.EmployeeId, text = "ملخص الأداء عند تغيير الوظيفة (SC-04): " + outcome }, tx);
                await Transfer(db, tx, r, to, ev, name, await WorkDays.Holidays(db, tx));
            }
            await Audit(db, tx, me, "إنجاز مهمة المدير", "task", tid, name, after: outcome);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // RP-11 وسجل الوقائع: للموارد البشرية
        api.MapGet("/special-cases/{cycleId:int}", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            await Me(ctx, db, Hr);
            var events = await db.QueryAsync(@"SELECT v.Id, v.CycleEmployeeId, v.Code, v.StartDate, v.EndDate, v.[Days], v.DecisionNo, v.Note, v.CreatedAt, v.IsCancelled, e.FullName, e.EmployeeNo
 FROM dbo.SpecialCaseEvents v JOIN dbo.CycleEmployees r ON r.Id = v.CycleEmployeeId JOIN dbo.Employees e ON e.Id = r.EmployeeId WHERE r.CycleId = @cycleId ORDER BY v.Id DESC", new { cycleId });
            var tasks = await db.QueryAsync(@"SELECT t.Id, t.Kind, t.Title, t.DueDate, t.DoneAt, a.FullName AS Assignee FROM dbo.ManagerTasks t JOIN dbo.Employees a ON a.Id = t.AssigneeId
 JOIN dbo.CycleEmployees r ON r.Id = t.CycleEmployeeId WHERE r.CycleId = @cycleId ORDER BY t.DoneAt, t.DueDate", new { cycleId });
            return Results.Ok(new { events, tasks });
        });
    }

    private static async Task Flag(SqlConnection db, IDbTransaction tx, RecordRow r, string code) =>
        await db.ExecuteAsync("UPDATE dbo.CycleEmployees SET SpecialCase = @code WHERE Id = @id AND (SpecialCase IS NULL OR SpecialCase IN ('SC-05', 'SC-07', 'SC-04'))", new { code, id = r.Id }, tx);

    private static async Task AddTask(SqlConnection db, IDbTransaction tx, RecordRow r, int assignee, string kind, string title, DateOnly? due, int eventId)
    {
        await db.ExecuteAsync(@"INSERT INTO dbo.ManagerTasks (CycleEmployeeId, AssigneeId, Kind, Title, DueDate, EventId, CreatedAt) VALUES (@id, @assignee, @kind, @title, @due, @eventId, @now)",
            new { id = r.Id, assignee, kind, title, due = due?.ToDateTime(TimeOnly.MinValue), eventId, now = AppClock.UtcNow }, tx);
        await Notify.Send(db, tx, "NT-TASK", assignee, r.Id, new() { ["title"] = title, ["employee"] = "", ["due"] = due is DateOnly d ? $" — الموعد {d:yyyy-MM-dd}" : "" });
    }

    /// <summary>النقل للمدير الجديد مع كل السجل، والمهام المعلقة تنتقل معه (BR-INT-01)، ثم اجتماع مراجعة الأهداف.</summary>
    private static async Task Transfer(SqlConnection db, IDbTransaction tx, RecordRow r, int to, int eventId, string name, ISet<DateOnly> holidays)
    {
        await db.ExecuteAsync("UPDATE dbo.CycleEmployees SET ManagerId = @to WHERE Id = @id; UPDATE dbo.ManagerTasks SET AssigneeId = @to WHERE CycleEmployeeId = @id AND DoneAt IS NULL AND AssigneeId = @from",
            new { to, id = r.Id, from = r.ManagerId ?? 0 }, tx);
        await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, Note, At) VALUES (@id, 'planning', 'transfer', @s, @s, NULL, N'نقل الملف للمدير الجديد (SC-04)', @now)",
            new { id = r.Id, s = r.State, now = AppClock.UtcNow }, tx);
        r.ManagerId = to;
        await AddTask(db, tx, r, to, "goals_review", $"اجتماع مراجعة أهداف {name} بعد انتقاله إليك؛ والتعديل بعد الربع الأول يمر بطلب تغيير (SC-04)", WorkDays.Add(AppClock.Today, 10, holidays), eventId);
    }

    /// <summary>SC-05 وSC-06: مجموع أيام الإجازات المرضية في الدورة، وفترة واحدة 30 يوماً فأكثر توسم بالقياس النسبي.</summary>
    private static async Task ApplySick(SqlConnection db, IDbTransaction tx, RecordRow r)
    {
        var periods = (await db.QueryAsync<int>("SELECT [Days] FROM dbo.SpecialCaseEvents WHERE CycleEmployeeId = @id AND Code = 'sick' AND IsCancelled = 0", new { id = r.Id }, tx)).ToList();
        var total = periods.Sum();
        await db.ExecuteAsync("UPDATE dbo.CycleEmployees SET SickLeaveDays = @total WHERE Id = @id", new { total = periods.Count == 0 ? (int?)null : total, id = r.Id }, tx);
        if (total > 100) await Flag(db, tx, r, "SC-06");
        else if (periods.Any(p => p >= 30)) await Flag(db, tx, r, "SC-05");
    }

    /// <summary>SC-08 وSC-11: العمل الفعلي في الدورة؛ أقل من 6 أشهر ← لا تقييم ولا استحقاق، وإلا فالاستحقاق نسبي.</summary>
    private static async Task ApplyWorked(SqlConnection db, IDbTransaction tx, RecordRow r, string code)
    {
        var year = await db.ExecuteScalarAsync<int>("SELECT [Year] FROM dbo.Cycles WHERE Id = @c", new { c = r.CycleId }, tx);
        var hire = await db.ExecuteScalarAsync<DateTime?>("SELECT HireDate FROM dbo.Employees WHERE Id = @e", new { e = r.EmployeeId }, tx);
        var start = new DateTime(year, 1, 1);
        if (hire is DateTime h && h > start) start = h;
        var span = (int)(new DateTime(year, 12, 31) - start).TotalDays + 1;
        var away = await db.ExecuteScalarAsync<int>("SELECT ISNULL(SUM([Days]), 0) FROM dbo.SpecialCaseEvents WHERE CycleEmployeeId = @id AND Code IN ('SC-08', 'SC-11') AND IsCancelled = 0", new { id = r.Id }, tx);
        var worked = Math.Max(0, span - away);
        var frozen = away > 0 && worked < MinWorkedDays;
        await db.ExecuteAsync(@"UPDATE dbo.CycleEmployees SET WorkedDays = @worked, Frozen = @frozen,
 RewardEligible = CASE WHEN @away = 0 THEN RewardEligible WHEN @frozen = 1 THEN 'no' ELSE 'prorata' END,
 ForcedExcluded = CASE WHEN @frozen = 1 THEN 1 ELSE ForcedExcluded END WHERE Id = @id",
            new { worked, frozen, away, id = r.Id }, tx);
        if (away > 0) await Flag(db, tx, r, code);
    }
}
