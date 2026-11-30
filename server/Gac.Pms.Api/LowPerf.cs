using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

public record LowPerfSessionReq(string? Kind, DateTime? SessionDate, string? Notes, string? Progress);
public record LowPerfPlanReq(string? ImprovementAreas, string? ImprovementPlan, bool Submit);
public record LowPerfCloseReq(string? Outcome, string? Reason);

/// <summary>
/// متابعة الأداء المنخفض (PR-10): يُفتح الملف آلياً عند تقدير مبدئي أو نهائي 1 أو 2 ويُشعَر المدير والموارد البشرية (BR-LOW-01)،
/// ثم جلسة رسمية مفصلة موثقة، وخطة تحسين يعتمدها مدير المدير، وجلسات متابعة بتذكير شهري، ثم الإغلاق بسبب.
/// الملف سري بين المدير المباشر ومديره والموارد البشرية (BR-LOW-03)؛ لا يراه الموظف ولا غيرهم.
/// والتصعيد بعد دورتين متتاليتين (BR-LOW-02) يُبنى مع تقييم نهاية العام.
/// </summary>
public static class LowPerf
{
    private static readonly string[] Hr = ["specialist", "hr_exec", "admin"];
    private static readonly string[] Progresses = ["improving", "no_change", "declining"];
    private static readonly string[] Outcomes = ["improved", "other"];

    public sealed class FileRow
    {
        public int Id { get; set; }
        public int CycleEmployeeId { get; set; }
        public string Trigger { get; set; } = "";
        public int TriggerRating { get; set; }
        public string State { get; set; } = "";
        public string ImprovementAreas { get; set; } = "";
        public string ImprovementPlan { get; set; } = "";
        public int? PlanApprovedBy { get; set; }
        public DateTime? PlanApprovedAt { get; set; }
        public bool Escalated { get; set; }
        public string? Outcome { get; set; }
        public int? ClosedBy { get; set; }
        public DateTime? ClosedAt { get; set; }
        public string CloseReason { get; set; } = "";
        public DateTime OpenedAt { get; set; }
        public DateTime? EscalatedAt { get; set; }
        public int? PriorRating { get; set; }
        public string? Action { get; set; }
        public string ActionNote { get; set; } = "";
        public DateTime? ActionAt { get; set; }
    }

    private static async Task<FileRow> Load(SqlConnection db, int fid, IDbTransaction? tx) =>
        await db.QuerySingleOrDefaultAsync<FileRow>("SELECT * FROM dbo.LowPerfFiles WHERE Id = @fid", new { fid }, tx) ?? throw NotFound("الملف غير موجود.");

    /// <summary>صلاحيات المستخدم على الملف: المدير المباشر (أو المفوَّض)، ومدير المدير، والموارد البشرية فقط.</summary>
    private static async Task<(RecordRow R, Planning.Roles Roles, bool Hr)> Access(SqlConnection db, Session me, FileRow f, IDbTransaction? tx)
    {
        var r = await Planning.LoadRecord(db, f.CycleEmployeeId, tx);
        var roles = await Planning.RolesFor(db, me, r, tx);
        var hr = me.Has(Hr);
        if (roles.Employee || !(roles.Manager || roles.NextLevel || hr)) throw Forbidden("ملفات متابعة الأداء سرية بين المدير المباشر ومديره والموارد البشرية (BR-LOW-03).");
        return (r, roles, hr);
    }

    /// <summary>يفتح ملفاً إن لم يكن للسجل ملف مفتوح، ويُشعر المدير ومختص إدارة الأداء (NT-07).</summary>
    public static async Task OpenIfNone(SqlConnection db, IDbTransaction tx, RecordRow r, string trigger, int rating)
    {
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.LowPerfFiles WHERE CycleEmployeeId = @id AND [State] <> 'closed'", new { id = r.Id }, tx) > 0) return;
        var fid = await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.LowPerfFiles (CycleEmployeeId, [Trigger], TriggerRating, [State], OpenedAt) OUTPUT INSERTED.Id
 VALUES (@id, @trigger, @rating, 'open', @now)", new { id = r.Id, trigger, rating, now = AppClock.UtcNow }, tx);
        await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, Note, At) VALUES (@id, 'lowperf', 'open', 'none', 'open', NULL, @note, @now)",
            new { id = r.Id, note = $"ملف #{fid}: {(trigger == "midyear" ? "تقدير مبدئي" : "تقييم نهائي")} {rating}", now = AppClock.UtcNow }, tx);
        await Audit(db, tx, null, "فتح ملف متابعة أداء منخفض آلياً (BR-LOW-01)", "lowperf", fid, await Planning.EmployeeName(db, r.EmployeeId, tx), after: new { trigger, rating });
        var vars = new Dictionary<string, string> { ["source"] = trigger == "midyear" ? "المراجعة نصف السنوية المبدئي" : "نهاية العام", ["rating"] = rating.ToString() };
        await Notify.ToManager(db, tx, "NT-07", r, vars);
        await ToSpecialists(db, tx, "NT-07", r, vars);
    }

    public static async Task ToSpecialists(SqlConnection db, IDbTransaction? tx, string code, RecordRow r, Dictionary<string, string>? extra = null, string? dedup = null)
    {
        var ids = await db.QueryAsync<int>(@"SELECT DISTINCT u.EmployeeId FROM dbo.Users u JOIN dbo.UserRoles ur ON ur.UserId = u.Id
 WHERE ur.RoleCode = 'specialist' AND u.IsActive = 1 AND u.EmployeeId IS NOT NULL", transaction: tx);
        foreach (var e in ids) await Notify.Planning(db, tx, code, r, e, extra, dedup is null ? null : $"{dedup}-{e}");
    }

    private static async Task Move(SqlConnection db, IDbTransaction tx, Session me, FileRow f, string action, int? behalf, string note)
    {
        var to = await db.QuerySingleOrDefaultAsync<string>("SELECT ToState FROM dbo.WfTransitions WHERE Stage = 'lowperf' AND Action = @action AND FromState = @from",
            new { action, from = f.State }, tx) ?? throw Bad("هذا الإجراء غير متاح في حالة الملف الحالية.");
        await db.ExecuteAsync("UPDATE dbo.LowPerfFiles SET [State] = @to WHERE Id = @id", new { to, id = f.Id }, tx);
        await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, OnBehalfOfEmployeeId, Note, At)
 VALUES (@rid, 'lowperf', @action, @from, @to, @u, @behalf, @note, @now)",
            new { rid = f.CycleEmployeeId, action, from = f.State, to, u = me.UserId, behalf, note = $"ملف #{f.Id}" + (note == "" ? "" : ": " + note), now = AppClock.UtcNow }, tx);
        f.State = to;
    }

    public static void Map(RouteGroupBuilder api)
    {
        // US-36: قائمة الملفات وحالتها وتاريخ آخر جلسة
        api.MapGet("/lowperf", async (HttpContext ctx, int? cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var acting = await ActingFor(db, me);
            var rows = (await db.QueryAsync<ListRow>(@"SELECT f.Id, f.CycleEmployeeId, r.EmployeeId, f.[Trigger], f.TriggerRating, f.[State], f.OpenedAt, f.ClosedAt, f.Escalated,
 e.FullName AS EmployeeName, e.JobTitle, x.ShortName AS ExecDeptName, m.FullName AS ManagerName, r.ManagerId, m.ManagerId AS NextLevelId,
 (SELECT MAX(s.SessionDate) FROM dbo.LowPerfSessions s WHERE s.FileId = f.Id) AS LastSession,
 (SELECT COUNT(*) FROM dbo.LowPerfSessions s WHERE s.FileId = f.Id) AS Sessions
 FROM dbo.LowPerfFiles f JOIN dbo.CycleEmployees r ON r.Id = f.CycleEmployeeId JOIN dbo.Employees e ON e.Id = r.EmployeeId
 LEFT JOIN dbo.ExecDepts x ON x.Id = e.ExecDeptId LEFT JOIN dbo.Employees m ON m.Id = r.ManagerId
 WHERE (@cycleId IS NULL OR r.CycleId = @cycleId) ORDER BY CASE WHEN f.[State] = 'closed' THEN 1 ELSE 0 END, f.OpenedAt DESC", new { cycleId })).ToList();
            if (!me.Has(Hr))
                rows = rows.Where(x => (x.ManagerId is int m && acting.Contains(m)) || (x.NextLevelId is int n && acting.Contains(n))).ToList();
            rows = rows.Where(x => x.EmployeeId != me.EmployeeId).ToList(); // لا يرى أحد ملفه
            var today = AppClock.Today.ToDateTime(TimeOnly.MinValue);
            foreach (var x in rows) x.DaysSinceLast = (int)(today - (x.LastSession ?? x.OpenedAt.AddHours(3).Date)).TotalDays;
            return Results.Ok(rows);
        });

        api.MapGet("/lowperf/{fid:int}", async (HttpContext ctx, int fid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var f = await Load(db, fid, null);
            var (r, roles, _) = await Access(db, me, f, null);
            var employee = await db.QuerySingleAsync("SELECT e.FullName, e.EmployeeNo, e.JobTitle, m.FullName AS ManagerName FROM dbo.Employees e LEFT JOIN dbo.Employees m ON m.Id = @mgr WHERE e.Id = @emp",
                new { emp = r.EmployeeId, mgr = r.ManagerId });
            var sessions = await db.QueryAsync(@"SELECT s.Id, s.Kind, s.SessionDate, s.Notes, s.Progress, s.CreatedAt, u.DisplayName AS Author, b.FullName AS OnBehalfOf
 FROM dbo.LowPerfSessions s JOIN dbo.Users u ON u.Id = s.AuthorUserId LEFT JOIN dbo.Employees b ON b.Id = s.OnBehalfOfEmployeeId WHERE s.FileId = @fid ORDER BY s.SessionDate, s.Id", new { fid });
            var log = await db.QueryAsync(@"SELECT l.Id, l.Action, l.FromState, l.ToState, l.Note, l.At, ISNULL(u.DisplayName, N'النظام') AS Actor FROM dbo.WfLog l LEFT JOIN dbo.Users u ON u.Id = l.ActorUserId
 WHERE l.CycleEmployeeId = @rid AND l.Stage = 'lowperf' AND l.Note LIKE @tag ORDER BY l.Id", new { rid = r.Id, tag = $"ملف #{fid}%" });
            var approvedBy = f.PlanApprovedBy is int pa ? await db.ExecuteScalarAsync<string>("SELECT DisplayName FROM dbo.Users WHERE Id = @pa", new { pa }) : null;
            var formal = await HasSession(db, fid, "formal", null);
            var followups = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.LowPerfSessions WHERE FileId = @fid AND Kind = 'followup' AND (@at IS NULL OR CreatedAt >= @at)", new { fid, at = f.PlanApprovedAt });
            return Results.Ok(new
            {
                file = f, employee, sessions, log, planApprovedBy = approvedBy, hasFormal = formal, followupsSinceApproval = followups,
                can = new
                {
                    session = roles.Manager && f.State != "closed",
                    plan = roles.Manager && f.State == "open",
                    submitPlan = roles.Manager && f.State == "open" && formal,
                    decide = (roles.NextLevel || me.Has("specialist")) && !roles.Manager && f.State == "awaiting_plan_approval",
                    close = (roles.Manager || me.Has("specialist")) && f.State == "in_followup" && followups > 0,
                    action = f.Escalated && f.Action is null && !roles.Manager && (roles.NextLevel || me.Has("specialist")),
                },
            });
        });

        // جلسة رسمية مفصلة أولاً، ثم جلسات المتابعة (US-35)
        api.MapPost("/lowperf/{fid:int}/sessions", async (HttpContext ctx, int fid, LowPerfSessionReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var f = await Load(db, fid, tx);
            var (r, roles, _) = await Access(db, me, f, tx);
            if (!roles.Manager) throw Forbidden("يوثّق الجلسات المدير المباشر أو من يفوّضه.");
            if (f.State == "closed") throw Bad("الملف مغلق.");
            var kind = req.Kind is "formal" or "followup" ? req.Kind : throw Bad("اختر نوع الجلسة.");
            var formal = await HasSession(db, fid, "formal", tx);
            if (!formal && kind != "formal") throw Bad("أول جلسة في الملف هي الجلسة الرسمية المفصلة (BR-MID-04).");
            if (formal && kind == "formal") throw Bad("وُثّقت الجلسة الرسمية من قبل؛ سجّل جلسة متابعة.");
            var notes = (req.Notes ?? "").Trim();
            if (notes == "") throw Bad("اكتب محضر الجلسة.");
            if (req.SessionDate is not DateTime sd) throw Bad("حدّد تاريخ الجلسة.");
            if (sd.Date > AppClock.Today.ToDateTime(TimeOnly.MinValue)) throw Bad("تاريخ الجلسة في المستقبل.");
            if (kind == "followup" && !Progresses.Contains(req.Progress ?? "")) throw Bad("اختر تقدير التقدم.");
            await db.ExecuteAsync(@"INSERT INTO dbo.LowPerfSessions (FileId, Kind, SessionDate, Notes, Progress, AuthorUserId, OnBehalfOfEmployeeId, CreatedAt)
 VALUES (@fid, @kind, @sd, @notes, @progress, @u, @behalf, @now)", new { fid, kind, sd = sd.Date, notes, progress = kind == "followup" ? req.Progress : null, u = me.UserId, behalf = roles.ManagerActingFor, now = AppClock.UtcNow }, tx);
            await Audit(db, tx, me, kind == "formal" ? "توثيق الجلسة الرسمية لمتابعة الأداء" : "توثيق جلسة متابعة أداء", "lowperf", fid, await Planning.EmployeeName(db, r.EmployeeId, tx), after: new { kind, sessionDate = sd.Date, notes, req.Progress });
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // مناطق التحسين وخطة التحسين، ورفعها لاعتماد مدير المدير
        api.MapPut("/lowperf/{fid:int}/plan", async (HttpContext ctx, int fid, LowPerfPlanReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var f = await Load(db, fid, tx);
            var (r, roles, _) = await Access(db, me, f, tx);
            if (!roles.Manager) throw Forbidden();
            if (f.State != "open") throw Bad("تُعدَّل الخطة قبل رفعها للاعتماد فقط.");
            var areas = (req.ImprovementAreas ?? "").Trim();
            var plan = (req.ImprovementPlan ?? "").Trim();
            if (req.Submit)
            {
                if (!await HasSession(db, fid, "formal", tx)) throw Bad("وثّق الجلسة الرسمية المفصلة قبل رفع الخطة (BR-MID-04).");
                if (areas == "" || plan == "") throw Bad("اكتب مناطق التحسين وخطة التحسين.");
            }
            var before = new { f.ImprovementAreas, f.ImprovementPlan };
            await db.ExecuteAsync("UPDATE dbo.LowPerfFiles SET ImprovementAreas = @areas, ImprovementPlan = @plan WHERE Id = @fid", new { fid, areas, plan }, tx);
            var name = await Planning.EmployeeName(db, r.EmployeeId, tx);
            await Audit(db, tx, me, req.Submit ? "رفع خطة تحسين الأداء للاعتماد" : "حفظ خطة تحسين الأداء", "lowperf", fid, name, before, new { areas, plan });
            if (req.Submit)
            {
                await Move(db, tx, me, f, "submit_plan", roles.ManagerActingFor, "");
                var nextLevel = r.ManagerId is int m ? await db.ExecuteScalarAsync<int?>("SELECT ManagerId FROM dbo.Employees WHERE Id = @m", new { m }, tx) : null;
                var vars = new Dictionary<string, string> { ["author"] = me.DisplayName };
                if (nextLevel is int nl) await Notify.Planning(db, tx, "NT-07P", r, nl, vars);
                else await ToSpecialists(db, tx, "NT-07P", r, vars);
            }
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // اعتماد الخطة أو إعادتها: مدير المدير (أو مختص إدارة الأداء)
        api.MapPost("/lowperf/{fid:int}/decide", async (HttpContext ctx, int fid, DecisionReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var f = await Load(db, fid, tx);
            var (r, roles, _) = await Access(db, me, f, tx);
            if (!(roles.NextLevel || me.Has("specialist")) || roles.Manager) throw Forbidden("يعتمد خطة التحسين مدير المدير المباشر أو مختص إدارة الأداء.");
            var action = req.Decision switch { "approve" => "approve_plan", "return" => "return_plan", _ => throw Bad("اختر القرار.") };
            var note = (req.Note ?? "").Trim();
            if (action == "return_plan" && note == "") throw Bad("اكتب سبب الإعادة (BR-WF-01).");
            if (action == "approve_plan")
                await db.ExecuteAsync("UPDATE dbo.LowPerfFiles SET PlanApprovedBy = @u, PlanApprovedAt = @now WHERE Id = @fid", new { fid, u = me.UserId, now = AppClock.UtcNow }, tx);
            await Move(db, tx, me, f, action, null, note);
            await Audit(db, tx, me, action == "approve_plan" ? "اعتماد خطة تحسين الأداء" : "إعادة خطة تحسين الأداء للمدير", "lowperf", fid, await Planning.EmployeeName(db, r.EmployeeId, tx), reason: note);
            await Notify.ToManager(db, tx, "NT-07D", r, new() { ["decision"] = action == "approve_plan" ? "اعتُمدت" : "أُعيدت للتعديل", ["note"] = note });
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // الإغلاق بسبب بعد جلسة متابعة واحدة على الأقل منذ اعتماد الخطة
        api.MapPost("/lowperf/{fid:int}/close", async (HttpContext ctx, int fid, LowPerfCloseReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var f = await Load(db, fid, tx);
            var (r, roles, _) = await Access(db, me, f, tx);
            if (!(roles.Manager || me.Has("specialist"))) throw Forbidden();
            var reason = (req.Reason ?? "").Trim();
            if (reason == "") throw Bad("اكتب سبب الإغلاق.");
            var outcome = Outcomes.Contains(req.Outcome ?? "") ? req.Outcome! : throw Bad("اختر نتيجة المتابعة.");
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.LowPerfSessions WHERE FileId = @fid AND Kind = 'followup' AND CreatedAt >= @at", new { fid, at = f.PlanApprovedAt ?? new DateTime(9999, 1, 1) }, tx) == 0)
                throw Bad("وثّق جلسة متابعة واحدة على الأقل بعد اعتماد الخطة قبل الإغلاق.");
            await db.ExecuteAsync("UPDATE dbo.LowPerfFiles SET Outcome = @outcome, CloseReason = @reason, ClosedBy = @u, ClosedAt = @now WHERE Id = @fid",
                new { fid, outcome, reason, u = me.UserId, now = AppClock.UtcNow }, tx);
            await Move(db, tx, me, f, "close", roles.ManagerActingFor, reason);
            await Audit(db, tx, me, "إغلاق ملف متابعة الأداء", "lowperf", fid, await Planning.EmployeeName(db, r.EmployeeId, tx), reason: reason, after: new { outcome });
            await tx.CommitAsync();
            return Results.NoContent();
        });
    }

    private static async Task<bool> HasSession(SqlConnection db, int fid, string kind, IDbTransaction? tx) =>
        await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.LowPerfSessions WHERE FileId = @fid AND Kind = @kind", new { fid, kind }, tx) > 0;

    /// <summary>NT-07: تذكير شهري للمدير إذا مضى 30 يوماً بلا جلسة في ملف غير مغلق.</summary>
    public static async Task<int> Reminders(SqlConnection db)
    {
        var sent = 0;
        var today = AppClock.Today.ToDateTime(TimeOnly.MinValue);
        var files = await db.QueryAsync<(int Id, int RecordId, DateTime OpenedAt, DateTime? LastSession)>(@"SELECT f.Id, f.CycleEmployeeId, f.OpenedAt,
 (SELECT MAX(s.SessionDate) FROM dbo.LowPerfSessions s WHERE s.FileId = f.Id) FROM dbo.LowPerfFiles f WHERE f.[State] <> 'closed'");
        foreach (var f in files)
        {
            var since = (int)(today - (f.LastSession ?? f.OpenedAt.AddHours(3).Date)).TotalDays;
            if (since < 30) continue;
            var r = await Planning.LoadRecord(db, f.RecordId);
            await Notify.ToManager(db, null, "NT-07M", r, new() { ["days"] = since.ToString() }, $"nt07m-{f.Id}-{today:yyyyMM}");
            sent++;
        }
        return sent;
    }

    public sealed class ListRow
    {
        public int Id { get; set; }
        public int CycleEmployeeId { get; set; }
        public int EmployeeId { get; set; }
        public string Trigger { get; set; } = "";
        public int TriggerRating { get; set; }
        public string State { get; set; } = "";
        public DateTime OpenedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public bool Escalated { get; set; }
        public string EmployeeName { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public string? ExecDeptName { get; set; }
        public string? ManagerName { get; set; }
        public int? ManagerId { get; set; }
        public int? NextLevelId { get; set; }
        public DateTime? LastSession { get; set; }
        public int Sessions { get; set; }
        public int DaysSinceLast { get; set; }
    }
}
