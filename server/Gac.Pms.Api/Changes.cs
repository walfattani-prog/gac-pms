using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>
/// المرحلة الثانية: تغيير الأهداف (PR-04) والمراجعات الدورية (PR-03).
/// حتى تاريخ التعديل المباشر (31 مارس) يعدّل المدير الأهداف المعتمدة مباشرة ويُبلَّغ الموظف (BR-CHG-01)،
/// وبعده يرفع طلباً يعتمده مختص إدارة الأداء وتبقى الأهداف الحالية نافذة حتى الاعتماد (BR-CHG-02).
/// كل تغيير يمر بقواعد التخطيط (BR-CHG-03) ويحفظ إصداراً جديداً بمن طلبه ومن اعتمده وسببه (BR-CHG-04).
/// </summary>
public static class Changes
{
    public static readonly string[] OpenStates = ["awaiting_manager", "returned_emp", "awaiting_hr", "returned"];
    private static readonly string[] Progresses = ["on_track", "at_risk", "off_track"];
    private static readonly string[] CheckInPhases = ["checkin1", "checkin2"];
    private static readonly Dictionary<string, string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
    };
    private const int MaxFiles = 5;
    private const int MaxFileBytes = 5 * 1024 * 1024;

    public sealed class RequestRow
    {
        public int Id { get; set; }
        public int CycleEmployeeId { get; set; }
        public string State { get; set; } = "";
        public int BaseVersion { get; set; }
        public string Proposed { get; set; } = "";
        public string Reason { get; set; } = "";
        public int RequestedBy { get; set; }
        public int? OnBehalfOfEmployeeId { get; set; }
        public DateTime SubmittedAt { get; set; }
        public int? DecidedBy { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string DecisionNote { get; set; } = "";
        public bool IsException { get; set; }
        public bool ByEmployee { get; set; }
        public string? EndorseNote { get; set; }
    }

    private const string RequestSelect = "SELECT Id, CycleEmployeeId, [State], BaseVersion, Proposed, Reason, RequestedBy, OnBehalfOfEmployeeId, SubmittedAt, DecidedBy, DecidedAt, DecisionNote, IsException, ByEmployee, EndorseNote FROM dbo.GoalChangeRequests";

    private static async Task<RequestRow> LoadRequest(SqlConnection db, int id, IDbTransaction? tx) =>
        await db.QuerySingleOrDefaultAsync<RequestRow>(RequestSelect + " WHERE Id = @id", new { id }, tx) ?? throw NotFound("الطلب غير موجود.");

    /// <summary>مسار التغيير المتاح اليوم للسجل: مباشر، أو بطلب، أو مغلق مع السبب.</summary>
    private sealed record Mode(string Kind, string? Why, DateTime DirectUntil, bool Exception);

    private static async Task<Mode> ModeFor(SqlConnection db, RecordRow r, IDbTransaction? tx)
    {
        var x = await db.QuerySingleAsync<(string Status, DateTime DirectUntil, DateTime? YearendOpens, bool YearendOpen)>(@"SELECT c.[Status], s.DirectChangeUntil, p.OpensOn, CAST(ISNULL(p.IsOpen, 0) AS BIT)
 FROM dbo.Cycles c JOIN dbo.CycleSettings s ON s.CycleId = c.Id LEFT JOIN dbo.CyclePhases p ON p.CycleId = c.Id AND p.Code = 'yearend' WHERE c.Id = @id", new { id = r.CycleId }, tx);
        var today = AppClock.Today.ToDateTime(TimeOnly.MinValue);
        if (x.Status != "open") return new("closed", "الدورة غير مفتوحة.", x.DirectUntil, false);
        if (r.State != "approved") return new("closed", "لا تُغيَّر الأهداف إلا بعد اعتماد التخطيط.", x.DirectUntil, false);
        if (today <= x.DirectUntil) return new("direct", null, x.DirectUntil, false);
        var yearend = x.YearendOpen || (x.YearendOpens is DateTime yo && today >= yo);
        if (!yearend) return new("request", null, x.DirectUntil, false);
        if (r.ChangeExceptionUntil is DateTime ex && today <= ex) return new("request", null, x.DirectUntil, true);
        return new("closed", "فُتحت مرحلة تقييم نهاية العام؛ لا يُقبل طلب تغيير إلا باستثناء من الموارد البشرية (BR-CHG-03).", x.DirectUntil, false);
    }

    public static void Map(RouteGroupBuilder api)
    {
        // تغيير الأهداف المعتمدة: مباشر حتى نهاية الربع الأول، وطلب بعده
        api.MapPost("/planning/records/{id:int}/changes", async (HttpContext ctx, int id, ChangeReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var r = await Planning.LoadRecord(db, id, tx);
            var roles = await Planning.RolesFor(db, me, r, tx);
            // كل مستخدم موظف: يطلب تغيير أهدافه بنفسه فيُرفع الطلب لمديره المباشر، والمدير يغيّر أهداف فريقه
            var byEmployee = !roles.Manager && roles.Employee;
            if (!roles.Manager && !byEmployee) throw Forbidden("تغيير الأهداف للموظف نفسه أو مديره المباشر أو من يفوّضه.");
            var mode = await ModeFor(db, r, tx);
            if (mode.Kind == "closed") throw Bad(mode.Why!);
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.GoalChangeRequests WHERE CycleEmployeeId = @id AND [State] IN @open", new { id, open = OpenStates }, tx) > 0)
                throw Bad(byEmployee ? "لديك طلب تغيير مفتوح. حدّثه أو اسحبه أولاً." : "يوجد طلب تغيير مفتوح لهذا الموظف. حدّثه أو اسحبه أولاً.");
            var reason = (req.Reason ?? "").Trim();
            if (reason == "") throw Bad("اكتب سبب التغيير (BR-CHG-04).");
            var goals = await Validate(db, r, req.Goals, tx);

            if (mode.Kind == "direct" && !byEmployee)
            {
                if ((req.Attachments ?? []).Count > 0) throw Bad("المرفقات لطلبات التغيير بعد نهاية الربع الأول فقط.");
                var before = await Planning.Snapshot(db, id, tx);
                await Planning.WriteGoals(db, tx, id, goals, true);
                var after = await Planning.Snapshot(db, id, tx);
                var version = await NewVersion(db, tx, r, "direct", reason, me.UserId, me.UserId, null);
                await Log(db, tx, me, r.Id, "direct", "approved", "approved", roles.ManagerActingFor, reason);
                await Audit(db, tx, me, "تعديل مباشر على الأهداف المعتمدة (BR-CHG-01)", "plan", id, await Planning.EmployeeName(db, r.EmployeeId, tx), before, after, reason);
                await Notify.Planning(db, tx, "NT-CHG", r, r.EmployeeId, new() { ["author"] = me.DisplayName, ["note"] = reason });
                await tx.CommitAsync();
                return Results.Ok(new { mode = "direct", version });
            }

            var files = Files(req.Attachments);
            var rid = await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.GoalChangeRequests (CycleEmployeeId, [State], BaseVersion, Proposed, Reason, RequestedBy, OnBehalfOfEmployeeId, SubmittedAt, IsException, ByEmployee)
 OUTPUT INSERTED.Id VALUES (@id, 'new', @v, @p, @reason, @u, @behalf, @now, @ex, @byEmployee)",
                new { id, v = r.PlanVersion, p = JsonSerializer.Serialize(goals, Json), reason, u = me.UserId, behalf = roles.ManagerActingFor, now = AppClock.UtcNow, ex = mode.Exception, byEmployee }, tx);
            await SaveFiles(db, tx, rid, files, me.UserId);
            if (byEmployee)
            {
                await Move(db, tx, me, r, rid, "propose", "new", null, reason);
                await Audit(db, tx, me, "رفع الموظف طلب تغيير أهدافه لمديره المباشر", "change", rid, await Planning.EmployeeName(db, r.EmployeeId, tx), await Planning.Snapshot(db, id, tx), new { goals }, reason);
                await Notify.ToManager(db, tx, "NT-05E", r, new() { ["note"] = reason });
                await tx.CommitAsync();
                return Results.Ok(new { mode = "employee", requestId = rid });
            }
            await Move(db, tx, me, r, rid, "submit", "new", roles.ManagerActingFor, reason);
            await Audit(db, tx, me, "رفع طلب تغيير أهداف (BR-CHG-02)", "change", rid, await Planning.EmployeeName(db, r.EmployeeId, tx), await Planning.Snapshot(db, id, tx), new { goals }, reason);
            await ToSpecialists(db, tx, "NT-05N", r, new() { ["author"] = me.DisplayName, ["note"] = reason });
            await tx.CommitAsync();
            return Results.Ok(new { mode = "request", requestId = rid });
        });

        // إعادة رفع طلب مُعاد بعد تعديله، أو سحبه
        api.MapPut("/changes/{rid:int}", async (HttpContext ctx, int rid, ChangeReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var q = await LoadRequest(db, rid, tx);
            var r = await Planning.LoadRecord(db, q.CycleEmployeeId, tx);
            var roles = await Planning.RolesFor(db, me, r, tx);
            var employeeEdit = q.State == "returned_emp";
            if (employeeEdit ? !roles.Employee : !roles.Manager) throw Forbidden();
            if (!employeeEdit && q.State != "returned") throw Bad("يُعدَّل الطلب بعد إعادته فقط.");
            if (employeeEdit && (await ModeFor(db, r, tx)) is { Kind: "closed" } closed) throw Bad(closed.Why!);
            var reason = (req.Reason ?? "").Trim();
            if (reason == "") throw Bad("اكتب سبب التغيير (BR-CHG-04).");
            var goals = await Validate(db, r, req.Goals, tx);
            var files = Files(req.Attachments, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChangeAttachments WHERE RequestId = @rid", new { rid }, tx));
            await db.ExecuteAsync("UPDATE dbo.GoalChangeRequests SET Proposed = @p, Reason = @reason, SubmittedAt = @now, BaseVersion = @v WHERE Id = @rid",
                new { rid, p = JsonSerializer.Serialize(goals, Json), reason, now = AppClock.UtcNow, v = r.PlanVersion }, tx);
            await SaveFiles(db, tx, rid, files, me.UserId);
            await Move(db, tx, me, r, rid, "resubmit", q.State, employeeEdit ? null : roles.ManagerActingFor, reason);
            await Audit(db, tx, me, "إعادة رفع طلب تغيير الأهداف", "change", rid, await Planning.EmployeeName(db, r.EmployeeId, tx), JsonSerializer.Deserialize<object>(q.Proposed), new { goals }, reason);
            if (employeeEdit) await Notify.ToManager(db, tx, "NT-05E", r, new() { ["note"] = reason });
            else await ToSpecialists(db, tx, "NT-05N", r, new() { ["author"] = me.DisplayName, ["note"] = reason });
            await tx.CommitAsync();
            return Results.NoContent();
        });

        api.MapPost("/changes/{rid:int}/withdraw", async (HttpContext ctx, int rid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var q = await LoadRequest(db, rid, tx);
            var r = await Planning.LoadRecord(db, q.CycleEmployeeId, tx);
            var roles = await Planning.RolesFor(db, me, r, tx);
            var mine = q.State is "awaiting_manager" or "returned_emp";
            if (mine ? !roles.Employee : !roles.Manager) throw Forbidden();
            await Move(db, tx, me, r, rid, "withdraw", q.State, mine ? null : roles.ManagerActingFor, "");
            await Audit(db, tx, me, "سحب طلب تغيير الأهداف", "change", rid, await Planning.EmployeeName(db, r.EmployeeId, tx));
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // مراجعة المدير المباشر لطلب رفعه الموظف: يعتمده مباشرة حتى نهاية فترة التعديل المباشر، أو يؤيده للموارد البشرية بعدها، أو يعيده، أو يرفضه
        api.MapPost("/changes/{rid:int}/review", async (HttpContext ctx, int rid, DecisionReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var action = req.Decision is "approve" or "reject" or "return" ? req.Decision : throw Bad("اختر القرار.");
            var note = (req.Note ?? "").Trim();
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var q = await LoadRequest(db, rid, tx);
            var r = await Planning.LoadRecord(db, q.CycleEmployeeId, tx);
            var roles = await Planning.RolesFor(db, me, r, tx);
            if (!roles.Manager) throw Forbidden("مراجعة طلب الموظف للمدير المباشر أو من يفوّضه.");
            if (q.State != "awaiting_manager") throw Bad("هذا الطلب ليس بانتظار المدير.");
            var name = await Planning.EmployeeName(db, r.EmployeeId, tx);
            string decision;
            if (action == "approve")
            {
                if (r.State != "approved") throw Bad("سجل التخطيط لم يعد معتمداً. أعد الطلب للموظف.");
                if (r.PlanVersion != q.BaseVersion) throw Bad("تغيّرت الأهداف النافذة بعد رفع الطلب. أعد الطلب للموظف ليحدّثه.");
                var mode = await ModeFor(db, r, tx);
                if (mode.Kind == "closed") throw Bad(mode.Why!);
                var goals = JsonSerializer.Deserialize<List<GoalReq>>(q.Proposed, Json) ?? [];
                var form = await Planning.CurrentAsRequest(db, r.Id, tx);
                var issues = PlanRules.Check(await Planning.RulesContext(db, r, tx), goals, form.DevPlan!);
                if (issues.Any(i => i.Blocking)) throw new RuleException(issues);
                await db.ExecuteAsync("UPDATE dbo.GoalChangeRequests SET EndorsedBy = @u, EndorsedAt = @now, EndorseNote = @note WHERE Id = @rid", new { rid, u = me.UserId, now = AppClock.UtcNow, note }, tx);
                if (mode.Kind == "direct")
                {
                    var before = await Planning.Snapshot(db, r.Id, tx);
                    await Planning.WriteGoals(db, tx, r.Id, goals, true);
                    var after = await Planning.Snapshot(db, r.Id, tx);
                    await NewVersion(db, tx, r, "request", q.Reason, q.RequestedBy, me.UserId, rid);
                    await db.ExecuteAsync("UPDATE dbo.GoalChangeRequests SET DecidedBy = @u, DecidedAt = @now, DecisionNote = @note WHERE Id = @rid", new { rid, u = me.UserId, now = AppClock.UtcNow, note }, tx);
                    await Move(db, tx, me, r, rid, "mgr_approve", q.State, roles.ManagerActingFor, note);
                    await Audit(db, tx, me, "اعتماد المدير طلب الموظف لتغيير أهدافه (BR-CHG-01)", "plan", r.Id, name, before, after, note);
                    decision = "اعتمد";
                }
                else
                {
                    await Move(db, tx, me, r, rid, "endorse", q.State, roles.ManagerActingFor, note);
                    await Audit(db, tx, me, "تأييد المدير طلب الموظف ورفعه للموارد البشرية (BR-CHG-02)", "change", rid, name, reason: note);
                    await ToSpecialists(db, tx, "NT-05N", r, new() { ["author"] = me.DisplayName, ["note"] = q.Reason });
                    decision = "أيّد ورفع للموارد البشرية";
                }
            }
            else
            {
                if (note == "") throw Bad("اكتب السبب؛ الرفض والإعادة يتطلبان سبباً (BR-WF-01).");
                await db.ExecuteAsync(action == "reject"
                    ? "UPDATE dbo.GoalChangeRequests SET DecidedBy = @u, DecidedAt = @now, DecisionNote = @note WHERE Id = @rid"
                    : "UPDATE dbo.GoalChangeRequests SET DecisionNote = @note WHERE Id = @rid", new { rid, u = me.UserId, now = AppClock.UtcNow, note }, tx);
                await Move(db, tx, me, r, rid, action == "reject" ? "mgr_reject" : "mgr_return", q.State, roles.ManagerActingFor, note);
                await Audit(db, tx, me, action == "reject" ? "رفض المدير طلب الموظف لتغيير أهدافه" : "إعادة المدير طلب تغيير الأهداف للموظف", "change", rid, name, reason: note);
                decision = action == "reject" ? "رفض" : "أعاد إليك للتعديل";
            }
            await Notify.Planning(db, tx, "NT-05R", r, r.EmployeeId, new() { ["decision"] = decision, ["note"] = note == "" ? "" : "الملاحظة: " + note });
            await tx.CommitAsync();
            return Results.Ok(new { state = (await LoadRequest(db, rid, null)).State });
        });

        // قرار الموارد البشرية: اعتماد، رفض، أو إعادة مع سبب (US-12)
        api.MapPost("/changes/{rid:int}/decide", async (HttpContext ctx, int rid, DecisionReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            var action = req.Decision is "approve" or "reject" or "return" ? req.Decision : throw Bad("اختر القرار.");
            var note = (req.Note ?? "").Trim();
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var q = await LoadRequest(db, rid, tx);
            var r = await Planning.LoadRecord(db, q.CycleEmployeeId, tx);
            if (q.State != "awaiting_hr") throw Bad("هذا الطلب ليس بانتظار قرار.");
            if (q.RequestedBy == me.UserId)
                throw Forbidden("لا يعتمد مقدم الطلب طلبه.");
            var name = await Planning.EmployeeName(db, r.EmployeeId, tx);
            if (action == "approve")
            {
                if (r.State != "approved") throw Bad("سجل التخطيط لم يعد معتمداً (أُعيد فتحه). أعد الطلب للمدير.");
                if (r.PlanVersion != q.BaseVersion) throw Bad("تغيّرت الأهداف النافذة بعد رفع الطلب. أعد الطلب للمدير ليحدّثه.");
                var goals = JsonSerializer.Deserialize<List<GoalReq>>(q.Proposed, Json) ?? [];
                var form = await Planning.CurrentAsRequest(db, r.Id, tx);
                var issues = PlanRules.Check(await Planning.RulesContext(db, r, tx), goals, form.DevPlan!);
                if (issues.Any(i => i.Blocking)) throw new RuleException(issues);
                var before = await Planning.Snapshot(db, r.Id, tx);
                await Planning.WriteGoals(db, tx, r.Id, goals, true);
                var after = await Planning.Snapshot(db, r.Id, tx);
                await NewVersion(db, tx, r, "request", q.Reason, q.RequestedBy, me.UserId, rid);
                await Audit(db, tx, me, "اعتماد طلب تغيير الأهداف وإحلال الإصدار الجديد", "plan", r.Id, name, before, after, note);
            }
            else if (note == "") throw Bad("اكتب السبب؛ الرفض والإعادة يتطلبان سبباً (BR-WF-01).");
            await db.ExecuteAsync("UPDATE dbo.GoalChangeRequests SET DecidedBy = @u, DecidedAt = @now, DecisionNote = @note WHERE Id = @rid",
                new { rid, u = me.UserId, now = AppClock.UtcNow, note }, tx);
            await Move(db, tx, me, r, rid, action, q.State, null, note);
            if (action != "approve") await Audit(db, tx, me, action == "reject" ? "رفض طلب تغيير الأهداف" : "إعادة طلب تغيير الأهداف للمدير", "change", rid, name, reason: note);
            var decision = action switch { "approve" => "اعتُمد", "reject" => "رُفض", _ => "أُعيد للتعديل" };
            var vars = new Dictionary<string, string> { ["decision"] = decision, ["note"] = note == "" ? "" : "الملاحظة: " + note };
            await Notify.ToManager(db, tx, "NT-05D", r, vars);
            if (action == "approve" || (q.ByEmployee && action == "reject")) await Notify.Planning(db, tx, "NT-05D", r, r.EmployeeId, vars);
            await tx.CommitAsync();
            return Results.Ok(new { state = (await LoadRequest(db, rid, null)).State });
        });

        // سجل طلبات التغيير (RP-03): الموارد البشرية ترى الكل، والمدير يرى طلبات فريقه
        api.MapGet("/changes", async (HttpContext ctx, int? cycleId, string? state) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            return Results.Ok(await ListRows(db, me, cycleId, state));
        });

        // RP-03 سجل تغيير الأهداف ملف Excel: الطلبات وأسبابها ونتيجتها وزمن الاعتماد
        api.MapGet("/changes/export", async (HttpContext ctx, int? cycleId, string? state) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var rows = await ListRows(db, me, cycleId, state);
            var names = (await db.QueryAsync<(string Code, string Name)>("SELECT Code, Name FROM dbo.WfStates WHERE Stage = 'change'")).ToDictionary(x => x.Code, x => x.Name);
            var bytes = Xlsx.Write("سجل تغيير الأهداف",
                ["رقم الطلب", "الموظف", "الرقم الوظيفي", "المسمى", "الإدارة التنفيذية", "المدير المباشر", "رافع الطلب", "تاريخ الرفع", "الحالة", "الأسباب والمبررات",
                 "صاحب القرار", "تاريخ القرار", "ملاحظة القرار", "أيام العمل حتى القرار", "استثناء", "المرفقات"],
                rows.Select(r => (IReadOnlyList<object?>)new object?[] { r.Id, r.EmployeeName, r.EmployeeNo, r.JobTitle, r.ExecDeptName, r.ManagerName, r.RequestedByName, r.SubmittedAt.AddHours(3),
                    names.GetValueOrDefault(r.State, r.State), r.Reason, r.DecidedByName, r.DecidedAt?.AddHours(3), r.DecisionNote, r.WorkDaysOpen, r.IsException ? "نعم" : "", r.Attachments }),
                [10, 26, 12, 26, 18, 22, 22, 12, 18, 50, 22, 12, 36, 12, 8, 9]);
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"سجل-تغيير-الأهداف-{AppClock.Today:yyyy-MM-dd}.xlsx");
        });

        api.MapGet("/changes/{rid:int}", async (HttpContext ctx, int rid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var q = await LoadRequest(db, rid, null);
            var r = await Planning.LoadRecord(db, q.CycleEmployeeId);
            var roles = await Planning.RolesFor(db, me, r);
            if (!roles.View && !me.Has("committee")) throw Forbidden("هذا الطلب خارج نطاق صلاحيتك.");
            var current = (await Planning.CurrentAsRequest(db, r.Id, null)).Goals!;
            var proposed = JsonSerializer.Deserialize<List<GoalReq>>(q.Proposed, Json) ?? [];
            var attachments = await db.QueryAsync("SELECT Id, FileName, SizeBytes, UploadedAt FROM dbo.ChangeAttachments WHERE RequestId = @rid ORDER BY Id", new { rid });
            var names = await db.QuerySingleAsync<(string Employee, string Requester, string? Decider)>(@"SELECT e.FullName, ru.DisplayName, du.DisplayName FROM dbo.Employees e, dbo.Users ru
 LEFT JOIN dbo.Users du ON du.Id = @d WHERE e.Id = @emp AND ru.Id = @req", new { emp = r.EmployeeId, req = q.RequestedBy, d = q.DecidedBy });
            var stale = q.State is "awaiting_hr" or "awaiting_manager" && r.PlanVersion != q.BaseVersion;
            var mine = q.State is "awaiting_manager" or "returned_emp";
            return Results.Ok(new
            {
                q.Id, q.CycleEmployeeId, q.State, q.Reason, q.SubmittedAt, q.DecidedAt, q.DecisionNote, q.IsException, q.ByEmployee, q.EndorseNote,
                employee = names.Employee, requestedBy = names.Requester, decidedBy = names.Decider,
                current, proposed, diff = Diff(current, proposed), attachments, stale,
                can = new
                {
                    decide = me.Has("specialist") && q.State == "awaiting_hr" && q.RequestedBy != me.UserId,
                    review = roles.Manager && q.State == "awaiting_manager",
                    edit = (roles.Manager && q.State == "returned") || (roles.Employee && q.State == "returned_emp"),
                    withdraw = mine ? roles.Employee : roles.Manager && OpenStates.Contains(q.State),
                },
            });
        });

        api.MapGet("/changes/attachments/{aid:int}", async (HttpContext ctx, int aid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var a = await db.QuerySingleOrDefaultAsync<(int RequestId, string FileName, string ContentType, byte[] Content)>(
                "SELECT RequestId, FileName, ContentType, Content FROM dbo.ChangeAttachments WHERE Id = @aid", new { aid }) ;
            if (a.Content is null) throw NotFound("المرفق غير موجود.");
            var q = await LoadRequest(db, a.RequestId, null);
            var roles = await Planning.RolesFor(db, me, await Planning.LoadRecord(db, q.CycleEmployeeId));
            if (!roles.View && !me.Has("committee")) throw Forbidden();
            return Results.File(a.Content, a.ContentType, a.FileName);
        });

        // استثناء الموارد البشرية لرفع طلب تغيير بعد فتح تقييم نهاية العام (BR-CHG-03): 5 أيام عمل
        api.MapPost("/planning/records/{id:int}/change-exception", async (HttpContext ctx, int id, ReasonReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            var reason = Clean(req.Reason);
            if (reason == "") throw Bad("اكتب سبب الاستثناء.");
            var r = await Planning.LoadRecord(db, id);
            var until = WorkDays.Add(AppClock.Today, 5, await WorkDays.Holidays(db)).ToDateTime(TimeOnly.MinValue);
            await db.ExecuteAsync("UPDATE dbo.CycleEmployees SET ChangeExceptionUntil = @until WHERE Id = @id", new { id, until });
            await Audit(db, null, me, "استثناء لرفع طلب تغيير بعد فتح تقييم نهاية العام (BR-CHG-03)", "plan", id, await Planning.EmployeeName(db, r.EmployeeId, null), r.ChangeExceptionUntil, until, reason);
            return Results.Ok(new { until });
        });

        // ملاحظة المراجعة الدورية (US-09): اختيارية، من المدير المباشر، ولا تُقفل أي مرحلة (BR-CHK-01)
        api.MapPut("/planning/records/{id:int}/checkins/{phase}", async (HttpContext ctx, int id, string phase, CheckInReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            if (!CheckInPhases.Contains(phase)) throw NotFound("المراجعة غير معروفة.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var r = await Planning.LoadRecord(db, id, tx);
            var roles = await Planning.RolesFor(db, me, r, tx);
            if (!roles.Manager) throw Forbidden("ملاحظة المراجعة الدورية للمدير المباشر أو من يفوّضه.");
            var p = await db.QuerySingleOrDefaultAsync<(string Status, DateTime? OpensOn, string? Name)>(
                "SELECT c.[Status], p.OpensOn, p.Name FROM dbo.Cycles c LEFT JOIN dbo.CyclePhases p ON p.CycleId = c.Id AND p.Code = @phase WHERE c.Id = @c", new { phase, c = r.CycleId }, tx);
            if (p.Status != "open") throw Bad("الدورة غير مفتوحة.");
            if (p.OpensOn is not DateTime opens || AppClock.Today.ToDateTime(TimeOnly.MinValue) < opens) throw Bad($"لم يبدأ موعد {p.Name ?? "المراجعة"} بعد.");
            if (r.State == "not_required") throw Bad("لا يتطلب سجل هذا الموظف متابعة أهداف.");
            var note = (req.Note ?? "").Trim();
            if (note == "") throw Bad("اكتب الملاحظة.");
            var progress = Progresses.Contains(req.Progress ?? "") ? req.Progress! : throw Bad("اختر تقدير التقدم.");
            if (req.MeetingDate is DateTime md && md.Date > AppClock.Today.ToDateTime(TimeOnly.MinValue)) throw Bad("تاريخ الاجتماع في المستقبل.");
            var before = await db.QuerySingleOrDefaultAsync("SELECT MeetingDate, Progress, Note FROM dbo.CheckIns WHERE CycleEmployeeId = @id AND PhaseCode = @phase", new { id, phase }, tx);
            var now = AppClock.UtcNow;
            await db.ExecuteAsync(@"MERGE dbo.CheckIns AS t USING (SELECT @id AS CycleEmployeeId, @phase AS PhaseCode) AS s
 ON t.CycleEmployeeId = s.CycleEmployeeId AND t.PhaseCode = s.PhaseCode
 WHEN MATCHED THEN UPDATE SET MeetingDate = @md, Progress = @progress, Note = @note, AuthorUserId = @u, OnBehalfOfEmployeeId = @behalf, UpdatedAt = @now
 WHEN NOT MATCHED THEN INSERT (CycleEmployeeId, PhaseCode, MeetingDate, Progress, Note, AuthorUserId, OnBehalfOfEmployeeId, CreatedAt, UpdatedAt)
 VALUES (@id, @phase, @md, @progress, @note, @u, @behalf, @now, @now);",
                new { id, phase, md = req.MeetingDate?.Date, progress, note, u = me.UserId, behalf = roles.ManagerActingFor, now }, tx);
            await Audit(db, tx, me, $"ملاحظة {p.Name}", "checkin", id, await Planning.EmployeeName(db, r.EmployeeId, tx), before, new { meetingDate = req.MeetingDate?.Date, progress, note });
            if (before is null) await Notify.Planning(db, tx, "NT-CHK", r, r.EmployeeId, new() { ["author"] = me.DisplayName, ["phase"] = p.Name ?? "" });
            await tx.CommitAsync();
            return Results.NoContent();
        });
    }

    /// <summary>الطلبات ضمن صلاحية المستخدم: الموارد البشرية ترى الكل، والمدير يرى طلبات فريقه (ومن فوّضه).</summary>
    public static async Task<List<ListRow>> ListRows(SqlConnection db, Session me, int? cycleId, string? state)
    {
        var acting = await ActingFor(db, me);
        var hr = me.Has("specialist", "hr_exec", "admin");
        var rows = (await db.QueryAsync<ListRow>(@"SELECT q.Id, q.CycleEmployeeId, q.[State], q.Reason, q.SubmittedAt, q.DecidedAt, q.DecisionNote, q.IsException,
 e.FullName AS EmployeeName, e.EmployeeNo, e.JobTitle, x.ShortName AS ExecDeptName, m.FullName AS ManagerName, r.ManagerId, ru.DisplayName AS RequestedByName, du.DisplayName AS DecidedByName,
 (SELECT COUNT(*) FROM dbo.ChangeAttachments a WHERE a.RequestId = q.Id) AS Attachments
 FROM dbo.GoalChangeRequests q JOIN dbo.CycleEmployees r ON r.Id = q.CycleEmployeeId JOIN dbo.Employees e ON e.Id = r.EmployeeId
 LEFT JOIN dbo.ExecDepts x ON x.Id = e.ExecDeptId LEFT JOIN dbo.Employees m ON m.Id = r.ManagerId
 JOIN dbo.Users ru ON ru.Id = q.RequestedBy LEFT JOIN dbo.Users du ON du.Id = q.DecidedBy
 WHERE q.[State] <> 'new' AND (@cycleId IS NULL OR r.CycleId = @cycleId) AND (@state IS NULL OR q.[State] = @state)
 ORDER BY CASE WHEN q.[State] IN ('awaiting_hr', 'awaiting_manager') THEN 0 ELSE 1 END, q.SubmittedAt DESC", new { cycleId, state })).ToList();
        if (!hr) rows = rows.Where(x => x.ManagerId is int m && acting.Contains(m)).ToList();
        var holidays = await WorkDays.Holidays(db);
        foreach (var x in rows)
            x.WorkDaysOpen = WorkDays.Between(DateOnly.FromDateTime(x.SubmittedAt.AddHours(3)), DateOnly.FromDateTime((x.DecidedAt ?? AppClock.UtcNow).AddHours(3)), holidays);
        return rows;
    }

    /// <summary>قواعد التخطيط كاملة على الأهداف المقترحة مع خطة التطوير الحالية (BR-CHG-03)، ورفض ما لا يغيّر شيئاً.</summary>
    private static async Task<List<GoalReq>> Validate(SqlConnection db, RecordRow r, List<GoalReq>? goals, IDbTransaction tx)
    {
        var ctx = await Planning.RulesContext(db, r, tx);
        if (!ctx.Level.HasGoals) throw Bad("مستوى هذا الموظف يُقيَّم بمعايير الأداء ولا أهداف له لتُغيَّر.");
        var list = goals ?? [];
        var current = await Planning.CurrentAsRequest(db, r.Id, tx);
        var issues = PlanRules.Check(ctx, list, current.DevPlan!);
        if (issues.Any(i => i.Blocking)) throw new RuleException(issues);
        if (Diff(current.Goals!, list).Count == 0) throw Bad("لم يتغير شيء في الأهداف.");
        return list;
    }

    private static List<(string Name, string Type, byte[] Bytes)> Files(List<AttachmentReq>? list, int existing = 0)
    {
        var files = new List<(string, string, byte[])>();
        foreach (var a in list ?? [])
        {
            var name = Path.GetFileName((a.FileName ?? "").Trim());
            var ext = Path.GetExtension(name);
            if (name == "" || !AllowedTypes.TryGetValue(ext, out var type)) throw Bad($"نوع المرفق «{name}» غير مسموح. المسموح: PDF وWord وExcel وPowerPoint والصور.");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(a.Base64 ?? ""); } catch (FormatException) { throw Bad($"تعذّرت قراءة المرفق «{name}»."); }
            if (bytes.Length == 0 || bytes.Length > MaxFileBytes) throw Bad($"حجم المرفق «{name}» يتجاوز 5 ميجابايت أو فارغ.");
            files.Add((name.Length > 200 ? name[^200..] : name, type, bytes));
        }
        if (existing + files.Count > MaxFiles) throw Bad($"الحد الأقصى {MaxFiles} مرفقات للطلب.");
        return files;
    }

    private static async Task SaveFiles(SqlConnection db, IDbTransaction tx, int rid, List<(string Name, string Type, byte[] Bytes)> files, int userId)
    {
        foreach (var f in files)
            await db.ExecuteAsync("INSERT INTO dbo.ChangeAttachments (RequestId, FileName, ContentType, SizeBytes, Content, UploadedBy) VALUES (@rid, @n, @t, @s, @c, @u)",
                new { rid, n = f.Name, t = f.Type, s = f.Bytes.Length, c = f.Bytes, u = userId }, tx);
    }

    /// <summary>انتقال الطلب بحسب WfTransitions (المرحلة change)، ويُسجَّل في WfLog على سجل الموظف مع رقم الطلب.</summary>
    private static async Task Move(SqlConnection db, IDbTransaction tx, Session me, RecordRow r, int rid, string action, string from, int? behalf, string note)
    {
        var t = await db.QuerySingleOrDefaultAsync<(string ToState, bool RequiresReason)>(
            "SELECT ToState, RequiresReason FROM dbo.WfTransitions WHERE Stage = 'change' AND Action = @action AND FromState = @from", new { action, from }, tx);
        if (t.ToState is null) throw Bad("هذا الإجراء غير متاح في حالة الطلب الحالية.");
        if (t.RequiresReason && note == "") throw Bad("اكتب السبب (BR-WF-01).");
        await db.ExecuteAsync("UPDATE dbo.GoalChangeRequests SET [State] = @to WHERE Id = @rid", new { rid, to = t.ToState }, tx);
        await Log(db, tx, me, r.Id, action, from, t.ToState, behalf, $"طلب #{rid}" + (note == "" ? "" : ": " + note));
    }

    private static Task Log(SqlConnection db, IDbTransaction tx, Session me, int recordId, string action, string from, string to, int? behalf, string note) =>
        db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, OnBehalfOfEmployeeId, Note, At)
 VALUES (@recordId, 'change', @action, @from, @to, @u, @behalf, @note, @now)",
            new { recordId, action, from, to, u = me.UserId, behalf, note, now = AppClock.UtcNow }, tx);

    private static async Task<int> NewVersion(SqlConnection db, IDbTransaction tx, RecordRow r, string kind, string reason, int requestedBy, int approvedBy, int? requestId)
    {
        var version = await db.ExecuteScalarAsync<int>("UPDATE dbo.CycleEmployees SET PlanVersion = PlanVersion + 1 OUTPUT INSERTED.PlanVersion WHERE Id = @id", new { id = r.Id }, tx);
        var snap = JsonSerializer.Serialize(await Planning.Snapshot(db, r.Id, tx), Json);
        await db.ExecuteAsync(@"INSERT INTO dbo.PlanVersions (CycleEmployeeId, VersionNo, Snapshot, Reason, ApprovedBy, RequestedBy, ChangeRequestId, Kind, CreatedAt)
 VALUES (@id, @version, @snap, @reason, @approvedBy, @requestedBy, @requestId, @kind, @now)",
            new { id = r.Id, version, snap, reason, approvedBy, requestedBy, requestId, kind, now = AppClock.UtcNow }, tx);
        r.PlanVersion = version;
        return version;
    }

    private static async Task ToSpecialists(SqlConnection db, IDbTransaction? tx, string code, RecordRow r, Dictionary<string, string>? extra = null, string? dedup = null)
    {
        var ids = await db.QueryAsync<int>(@"SELECT DISTINCT u.EmployeeId FROM dbo.Users u JOIN dbo.UserRoles ur ON ur.UserId = u.Id
 WHERE ur.RoleCode = 'specialist' AND u.IsActive = 1 AND u.EmployeeId IS NOT NULL", transaction: tx);
        foreach (var e in ids) await Notify.Planning(db, tx, code, r, e, extra, dedup is null ? null : $"{dedup}-{e}");
    }

    // ---------------------------------------------------------------- الفروق بين إصدارين
    public sealed record Change(int Goal, string Field, string? Before, string? After);

    public static List<Change> Diff(List<GoalReq> a, List<GoalReq> b)
    {
        var list = new List<Change>();
        for (var i = 0; i < Math.Max(a.Count, b.Count); i++)
        {
            var x = i < a.Count ? a[i] : null;
            var y = i < b.Count ? b[i] : null;
            if (x is null) { list.Add(new(i + 1, "هدف مضاف", null, Title(y!))); continue; }
            if (y is null) { list.Add(new(i + 1, "هدف محذوف", Title(x), null)); continue; }
            void F(string field, object? p, object? q)
            {
                var s1 = Show(p); var s2 = Show(q);
                if (s1 != s2) list.Add(new(i + 1, field, s1, s2));
            }
            F("النص", Clean(x.Text), Clean(y.Text));
            F("الهدف النوعي", x.QualGoalId, y.QualGoalId);
            F("الوزن", x.Weight, y.Weight);
            F("نوع المستهدف", x.TargetType, y.TargetType);
            F("القيمة المستهدفة", x.TargetValue, y.TargetValue);
            F("الاتجاه", x.Direction, y.Direction);
            F("المعادلة", Clean(x.Formula), Clean(y.Formula));
            F("مصدر البيانات", Clean(x.DataSource), Clean(y.DataSource));
            F("المؤشر المرتبط", x.KpiId, y.KpiId);
            F("تاريخ البداية", x.StartDate, y.StartDate);
            F("تاريخ النهاية", x.EndDate, y.EndDate);
            F("جدول النتائج", string.Join(" | ", (x.Outcomes ?? []).Where(o => Clean(o.Outcome) != "").Select(o => $"{Clean(o.Outcome)}={o.Level}")),
                string.Join(" | ", (y.Outcomes ?? []).Where(o => Clean(o.Outcome) != "").Select(o => $"{Clean(o.Outcome)}={o.Level}")));
        }
        return list;
    }

    private static string Title(GoalReq g) => g.Kind == "qual" ? $"هدف نوعي #{g.QualGoalId} ({Show(g.Weight)}%)" : $"{Clean(g.Text)} ({Show(g.Weight)}%)";

    private static string? Show(object? v) => v switch
    {
        null => null,
        decimal d => d.ToString("0.####"),
        DateTime t => t.ToString("yyyy-MM-dd"),
        string s => s == "" ? null : s,
        _ => v.ToString(),
    };

    // ---------------------------------------------------------------- ما يُعرض مع نموذج السجل
    public static async Task<object> Info(SqlConnection db, Session me, RecordRow r, Planning.Roles roles, bool hasGoals)
    {
        var mode = await ModeFor(db, r, null);
        var open = await db.QuerySingleOrDefaultAsync<OpenRow>("SELECT TOP 1 Id, [State], SubmittedAt, Reason, DecisionNote FROM dbo.GoalChangeRequests WHERE CycleEmployeeId = @id AND [State] IN @open ORDER BY Id DESC",
            new { id = r.Id, open = OpenStates });
        var count = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.GoalChangeRequests WHERE CycleEmployeeId = @id AND [State] <> 'new'", new { id = r.Id });
        return new
        {
            mode = hasGoals ? mode.Kind : "closed",
            why = hasGoals ? mode.Why : "مستوى هذا الموظف يُقيَّم بمعايير الأداء ولا أهداف له.",
            directUntil = mode.DirectUntil,
            exception = mode.Exception,
            exceptionUntil = r.ChangeExceptionUntil,
            openRequest = open,
            requests = count,
            asEmployee = !roles.Manager && roles.Employee,
            canChange = (roles.Manager || roles.Employee) && hasGoals && mode.Kind != "closed" && open is null,
            canUpdate = hasGoals && ((roles.Manager && open?.State == "returned") || (roles.Employee && open?.State == "returned_emp")),
            canReview = roles.Manager && open?.State == "awaiting_manager",
            canGrantException = me.Has("specialist") && hasGoals && r.State == "approved" && mode.Kind == "closed" && mode.Why?.Contains("BR-CHG-03") == true,
        };
    }

    public static async Task<object> Versions(SqlConnection db, int recordId)
    {
        var rows = (await db.QueryAsync<VersionRow>(
            @"SELECT v.VersionNo, v.Snapshot, v.Reason, v.Kind, v.CreatedAt, a.DisplayName AS ApprovedBy, q.DisplayName AS RequestedBy, v.ChangeRequestId FROM dbo.PlanVersions v
 LEFT JOIN dbo.Users a ON a.Id = v.ApprovedBy LEFT JOIN dbo.Users q ON q.Id = v.RequestedBy WHERE v.CycleEmployeeId = @recordId ORDER BY v.VersionNo", new { recordId })).ToList();
        var result = new List<object>();
        List<GoalReq>? prev = null;
        foreach (var v in rows)
        {
            List<GoalReq> goals;
            try { goals = JsonSerializer.Deserialize<SnapshotDoc>(v.Snapshot, Json)?.Goals ?? []; } catch (JsonException) { goals = []; }
            result.Add(new
            {
                v.VersionNo, v.Kind, v.Reason, v.CreatedAt, v.ApprovedBy, requestedBy = v.RequestedBy ?? v.ApprovedBy, v.ChangeRequestId,
                changes = prev is null ? new List<Change>() : Diff(prev, goals),
            });
            prev = goals;
        }
        result.Reverse();
        return result;
    }

    private sealed class VersionRow
    {
        public int VersionNo { get; set; }
        public string Snapshot { get; set; } = "";
        public string Reason { get; set; } = "";
        public string Kind { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public string? ApprovedBy { get; set; }
        public string? RequestedBy { get; set; }
        public int? ChangeRequestId { get; set; }
    }

    private sealed class SnapshotDoc { public List<GoalReq>? Goals { get; set; } }

    public static async Task<object> CheckIns(SqlConnection db, RecordRow r, Planning.Roles roles)
    {
        var phases = await db.QueryAsync<(string Code, string Name, DateTime OpensOn, DateTime ClosesOn)>(
            "SELECT Code, Name, OpensOn, ClosesOn FROM dbo.CyclePhases WHERE CycleId = @c AND Code IN @codes ORDER BY SortOrder", new { c = r.CycleId, codes = CheckInPhases });
        var notes = (await db.QueryAsync<(string PhaseCode, DateTime? MeetingDate, string Progress, string Note, DateTime UpdatedAt, string Author)>(
            @"SELECT k.PhaseCode, k.MeetingDate, k.Progress, k.Note, k.UpdatedAt, u.DisplayName FROM dbo.CheckIns k JOIN dbo.Users u ON u.Id = k.AuthorUserId WHERE k.CycleEmployeeId = @id",
            new { id = r.Id })).ToDictionary(x => x.PhaseCode);
        var today = AppClock.Today.ToDateTime(TimeOnly.MinValue);
        return phases.Select(p =>
        {
            notes.TryGetValue(p.Code, out var n);
            return new
            {
                phase = p.Code, p.Name, p.OpensOn, p.ClosesOn,
                started = today >= p.OpensOn,
                note = n.Note is null ? null : new { n.MeetingDate, n.Progress, n.Note, n.UpdatedAt, n.Author },
                canEdit = roles.Manager && today >= p.OpensOn && r.State != "not_required",
            };
        }).ToList();
    }

    public sealed class OpenRow
    {
        public int Id { get; set; }
        public string State { get; set; } = "";
        public DateTime SubmittedAt { get; set; }
        public string Reason { get; set; } = "";
        public string DecisionNote { get; set; } = "";
    }

    public sealed class ListRow
    {
        public int Id { get; set; }
        public int CycleEmployeeId { get; set; }
        public string State { get; set; } = "";
        public string Reason { get; set; } = "";
        public DateTime SubmittedAt { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string DecisionNote { get; set; } = "";
        public bool IsException { get; set; }
        public string EmployeeName { get; set; } = "";
        public string EmployeeNo { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public string? ExecDeptName { get; set; }
        public string? ManagerName { get; set; }
        public int? ManagerId { get; set; }
        public string RequestedByName { get; set; } = "";
        public string? DecidedByName { get; set; }
        public int Attachments { get; set; }
        public int WorkDaysOpen { get; set; }
    }

    // ---------------------------------------------------------------- التذكيرات الدورية (NT-03، NT-04، NT-05)
    public static async Task<int> Reminders(SqlConnection db)
    {
        var today = AppClock.Today;
        var todayDt = today.ToDateTime(TimeOnly.MinValue);
        var holidays = await WorkDays.Holidays(db);
        var sent = 0;
        var cycles = await db.QueryAsync<(int Id, string Name, DateTime DirectUntil, int ActionReminderDays)>(
            "SELECT c.Id, c.Name, s.DirectChangeUntil, s.ActionReminderDays FROM dbo.Cycles c JOIN dbo.CycleSettings s ON s.CycleId = c.Id WHERE c.[Status] = 'open'");
        foreach (var c in cycles)
        {
            var managers = (await db.QueryAsync<int>(@"SELECT DISTINCT ManagerId FROM dbo.CycleEmployees WHERE CycleId = @id AND IsIncluded = 1 AND ManagerId IS NOT NULL
 AND [State] <> 'not_required'", new { id = c.Id })).ToList();

            // NT-03: بداية شهر المراجعة الدورية
            var phases = await db.QueryAsync<(string Code, string Name, DateTime OpensOn, DateTime ClosesOn)>(
                "SELECT Code, Name, OpensOn, ClosesOn FROM dbo.CyclePhases WHERE CycleId = @id AND Code IN @codes", new { id = c.Id, codes = CheckInPhases });
            foreach (var p in phases.Where(p => todayDt >= p.OpensOn && todayDt <= p.ClosesOn))
                foreach (var m in managers)
                {
                    await Notify.Send(db, null, "NT-03", m, null, new() { ["phase"] = p.Name, ["cycle"] = c.Name, ["due"] = p.ClosesOn.ToString("yyyy-MM-dd") }, $"nt03-{c.Id}-{p.Code}-{m}");
                    sent++;
                }

            // NT-04: قبل نهاية التعديل المباشر بـ 5 أيام عمل
            var until = DateOnly.FromDateTime(c.DirectUntil);
            if (today <= until && WorkDays.Between(today, until, holidays) <= 5)
                foreach (var m in managers)
                {
                    await Notify.Send(db, null, "NT-04", m, null, new() { ["cycle"] = c.Name, ["due"] = until.ToString("yyyy-MM-dd") }, $"nt04-{c.Id}-{until:yyyyMMdd}-{m}");
                    sent++;
                }

            // NT-05: طلب تغيير بلا قرار بعد أيام العمل المضبوطة (3)
            var waiting = await db.QueryAsync<(int Id, int RecordId, DateTime SubmittedAt)>(@"SELECT q.Id, q.CycleEmployeeId, q.SubmittedAt FROM dbo.GoalChangeRequests q
 JOIN dbo.CycleEmployees r ON r.Id = q.CycleEmployeeId WHERE r.CycleId = @id AND q.[State] = 'awaiting_hr'", new { id = c.Id });
            foreach (var w in waiting)
            {
                var days = WorkDays.Between(DateOnly.FromDateTime(w.SubmittedAt.AddHours(3)), today, holidays);
                if (days < c.ActionReminderDays) continue;
                var r = await Planning.LoadRecord(db, w.RecordId);
                await ToSpecialists(db, null, "NT-05X", r, new() { ["days"] = days.ToString() }, $"nt05x-{w.Id}-{w.SubmittedAt:yyyyMMddHHmm}");
                sent++;
            }
        }
        return sent;
    }
}
