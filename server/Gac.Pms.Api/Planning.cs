using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>
/// تخطيط الأداء (PR-02) ومحرك الاعتماد: الانتقالات المسموحة مخزّنة في WfTransitions، والمعتمد يُستمد من الهيكل،
/// والتفويض يُحترم ويُسجَّل، وكل انتقال يُكتب في WfLog (BR-WF-01).
/// </summary>
public static class Planning
{
    public const string RecordSelect = @"SELECT Id, CycleId, EmployeeId, LevelCode, TitleProfileId, ManagerId, IsIncluded, ForcedExcluded, RewardEligible, SpecialCase,
 InternalOnly, MaxGoals, NoMinGoals, PlanDueDate, OverrideReason, [State], StateAt, ManagerApprovedAt, ApprovedAt, AutoApproved, PlanVersion, ChangeExceptionUntil, SickLeaveDays, WorkedDays, Frozen FROM dbo.CycleEmployees";

    public static readonly string[] EditableByEmployee = ["not_started", "draft", "returned"];

    /// <summary>صفة المستخدم تجاه السجل.</summary>
    public sealed class Roles
    {
        public bool Employee { get; set; }
        public bool Manager { get; set; }
        public int? ManagerActingFor { get; set; } // المدير الأصلي إن كان المستخدم مفوَّضاً
        public bool NextLevel { get; set; }
        public bool Specialist { get; set; }
        public bool Calibrator { get; set; } // عضو في فريق معايرة وحدة الموظف (US-25)
        public bool View { get; set; }
    }

    public static async Task<Roles> RolesFor(SqlConnection db, Session me, RecordRow r, IDbTransaction? tx = null)
    {
        var acting = await ActingFor(db, me, tx);
        var nextLevel = r.ManagerId is int m ? await db.ExecuteScalarAsync<int?>("SELECT ManagerId FROM dbo.Employees WHERE Id = @m", new { m }, tx) : null;
        var roles = new Roles
        {
            Employee = me.EmployeeId == r.EmployeeId,
            Manager = r.ManagerId is int mm && acting.Contains(mm) && me.EmployeeId != r.EmployeeId,
            NextLevel = nextLevel is int nl && acting.Contains(nl) && me.EmployeeId != r.EmployeeId,
            Specialist = me.Has("specialist"),
        };
        if (roles.Manager && r.ManagerId != me.EmployeeId) roles.ManagerActingFor = r.ManagerId;
        roles.Calibrator = !roles.Employee && await Calibration.IsTeamMemberFor(db, me.UserId, r, tx);
        roles.View = roles.Employee || roles.Manager || roles.NextLevel || roles.Calibrator || me.SeesAll || (await Scope(db, me, tx)).Contains(r.EmployeeId);
        return roles;
    }

    public static async Task<RecordRow> LoadRecord(SqlConnection db, int id, IDbTransaction? tx = null) =>
        await db.QuerySingleOrDefaultAsync<RecordRow>(RecordSelect + " WHERE Id = @id", new { id }, tx) ?? throw NotFound("السجل غير موجود.");

    public static void Map(RouteGroupBuilder api)
    {
        // سجلي في الدورة
        api.MapGet("/planning/{cycleId:int}/mine", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            if (me.EmployeeId is null) return Results.Ok(new { id = (int?)null });
            var id = await db.ExecuteScalarAsync<int?>("SELECT Id FROM dbo.CycleEmployees WHERE CycleId = @cycleId AND EmployeeId = @e AND IsIncluded = 1", new { cycleId, e = me.EmployeeId });
            return Results.Ok(new { id });
        });

        // فريقي: من أنا مديرهم المباشر (أو مفوَّض عنه)، ومن أنا مدير مديرهم (RP-13)
        api.MapGet("/planning/{cycleId:int}/team", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var acting = await ActingFor(db, me);
            if (acting.Count == 0) return Results.Ok(new { direct = Array.Empty<object>(), nextLevel = Array.Empty<object>() });
            const string sel = @"SELECT r.Id, r.EmployeeId, e.FullName, e.JobTitle, e.EmployeeNo, r.LevelCode, r.[State], r.StateAt, r.ManagerId, m.FullName AS ManagerName,
 r.SpecialCase, r.PlanDueDate, r.ManagerApprovedAt, r.AutoApproved, (SELECT COUNT(*) FROM dbo.RecordComments c WHERE c.CycleEmployeeId = r.Id AND c.Kind = 'next_level' AND c.SeenAt IS NULL) AS UnseenNotes,
 CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.CheckIns k WHERE k.CycleEmployeeId = r.Id AND k.PhaseCode = 'checkin1') THEN 1 ELSE 0 END AS BIT) AS CheckIn1,
 CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.CheckIns k WHERE k.CycleEmployeeId = r.Id AND k.PhaseCode = 'checkin2') THEN 1 ELSE 0 END AS BIT) AS CheckIn2,
 (SELECT TOP 1 q.[State] FROM dbo.GoalChangeRequests q WHERE q.CycleEmployeeId = r.Id AND q.[State] IN ('awaiting_hr', 'returned') ORDER BY q.Id DESC) AS OpenChange
 FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId LEFT JOIN dbo.Employees m ON m.Id = r.ManagerId
 WHERE r.CycleId = @cycleId AND r.IsIncluded = 1 AND ";
            var direct = await db.QueryAsync(sel + "r.ManagerId IN @acting ORDER BY e.FullName", new { cycleId, acting });
            var next = await db.QueryAsync(sel + "r.ManagerId IN (SELECT Id FROM dbo.Employees WHERE ManagerId IN @acting) AND r.EmployeeId NOT IN @acting ORDER BY m.FullName, e.FullName", new { cycleId, acting });
            return Results.Ok(new { direct, nextLevel = next });
        });

        // لوحة الالتزام بالتخطيط (RP-01): حسب الإدارة التنفيذية والإدارة، ضمن نطاق المستخدم
        api.MapGet("/planning/{cycleId:int}/compliance", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var scope = await Scope(db, me);
            var rows = (await db.QueryAsync<ComplianceRow>(@"SELECT r.Id, r.EmployeeId, e.FullName, e.JobTitle, e.ExecDeptId, e.DepartmentId, r.[State], r.StateAt, r.PlanDueDate,
 m.FullName AS ManagerName, r.ManagerId FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId LEFT JOIN dbo.Employees m ON m.Id = r.ManagerId
 WHERE r.CycleId = @cycleId AND r.IsIncluded = 1 AND r.[State] <> 'not_required'", new { cycleId })).Where(x => scope.Contains(x.EmployeeId)).ToList();
            var closes = await db.ExecuteScalarAsync<DateTime?>("SELECT ClosesOn FROM dbo.CyclePhases WHERE CycleId = @cycleId AND Code = 'planning'", new { cycleId });
            var today = AppClock.Today.ToDateTime(TimeOnly.MinValue);
            foreach (var x in rows) x.Late = x.State != "approved" && (x.PlanDueDate ?? closes) < today;
            return Results.Ok(new { rows, closesOn = closes });
        });

        api.MapGet("/planning/records/{id:int}", async (HttpContext ctx, int id) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var r = await LoadRecord(db, id);
            var roles = await RolesFor(db, me, r);
            if (!roles.View) throw Forbidden("هذا السجل خارج نطاق صلاحيتك.");
            // ملاحظات مدير المدير تُعلَّم مقروءة عند فتح المدير للسجل
            if (roles.Manager) await db.ExecuteAsync("UPDATE dbo.RecordComments SET SeenAt = SYSUTCDATETIME() WHERE CycleEmployeeId = @id AND Kind = 'next_level' AND SeenAt IS NULL", new { id });
            return Results.Ok(await Form(db, me, r, roles));
        });

        // حفظ أو إرسال: من الموظف في حالاته، أو من المدير (تعديل، أو إدخال نيابةً عن الموظف — US-05)
        api.MapPut("/planning/records/{id:int}", async (HttpContext ctx, int id, PlanReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var r = await LoadRecord(db, id, tx);
            await RequirePlanningOpen(db, r, tx);
            var roles = await RolesFor(db, me, r, tx);
            string action;
            if (roles.Employee && EditableByEmployee.Contains(r.State)) action = req.Submit ? "submit" : "save";
            else if (roles.Manager && (r.State == "awaiting_manager" || EditableByEmployee.Contains(r.State))) action = "manager_save";
            else if (roles.Employee || roles.Manager) throw Bad("لا يمكن تعديل السجل في حالته الحالية.");
            else throw Forbidden("لا يملك هذا الحساب تعديل هذا السجل.");

            var goals = req.Goals ?? [];
            var dev = req.DevPlan ?? [];
            var ctxRules = await RulesContext(db, r, tx);
            var issues = PlanRules.Check(ctxRules, goals, dev);
            if (req.Submit && issues.Any(i => i.Blocking)) throw new RuleException(issues);
            if (req.Submit && r.ManagerId is null) throw Bad("لا يوجد مدير مباشر مسجَّل لهذا الموظف. راجع مختص إدارة الأداء.");

            var before = await Snapshot(db, id, tx);
            await WriteGoals(db, tx, id, goals, ctxRules.Level.HasGoals);
            await WriteDev(db, tx, id, dev);
            var after = await Snapshot(db, id, tx);
            await Transition(db, tx, me, r, action, roles.ManagerActingFor, "");
            await Audit(db, tx, me, action == "submit" ? "إرسال الأهداف للمدير" : action == "manager_save" ? "تعديل المدير على الأهداف" : "حفظ مسودة الأهداف",
                "plan", id, await EmployeeName(db, r.EmployeeId, tx), before, after);
            if (action == "submit") await Notify.ToManager(db, tx, "NT-02M", r);
            await tx.CommitAsync();
            return Results.Ok(new { state = (await LoadRecord(db, id)).State, issues });
        });

        api.MapPost("/planning/records/{id:int}/return", (HttpContext ctx, int id, ReasonReq req) => Act(ctx, id, "return", req.Reason));
        api.MapPost("/planning/records/{id:int}/approve", (HttpContext ctx, int id) => Act(ctx, id, "approve", null));
        api.MapPost("/planning/records/{id:int}/consent", (HttpContext ctx, int id) => Act(ctx, id, "consent", null));
        api.MapPost("/planning/records/{id:int}/reopen", (HttpContext ctx, int id, ReasonReq req) => Act(ctx, id, "reopen", req.Reason));

        // ملاحظة مدير المدير: اطلاع وملاحظات دون خطوة اعتماد ولا إيقاف للسجل (النقطة 26)
        api.MapPost("/planning/records/{id:int}/comments", async (HttpContext ctx, int id, TextReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var text = Clean(req.Text);
            if (text == "") throw Bad("اكتب الملاحظة.");
            if (text.Length > 2000) throw Bad("الملاحظة أطول من المسموح.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var r = await LoadRecord(db, id, tx);
            var roles = await RolesFor(db, me, r, tx);
            var kind = roles.NextLevel ? "next_level" : roles.Manager || roles.Employee || roles.Specialist ? "note" : throw Forbidden("لا تملك إضافة ملاحظة على هذا السجل.");
            await db.ExecuteAsync("INSERT INTO dbo.RecordComments (CycleEmployeeId, Kind, AuthorUserId, AuthorEmployeeId, [Text]) VALUES (@id, @kind, @u, @e, @text)",
                new { id, kind, u = me.UserId, e = me.EmployeeId, text }, tx);
            await Audit(db, tx, me, kind == "next_level" ? "ملاحظة مدير المدير" : "ملاحظة على السجل", "plan", id, await EmployeeName(db, r.EmployeeId, tx), after: text);
            // ملاحظة مدير المدير تصل للمدير المباشر (ولمن فوّضه)، وتظهر في سجله غير مقروءة حتى يفتحه
            if (kind == "next_level")
            {
                if (r.ManagerId is null) throw Bad("لا يوجد مدير مباشر مسجَّل لهذا الموظف لتصله الملاحظة.");
                await Notify.ToManager(db, tx, "NT-NL", r, new() { ["author"] = me.DisplayName, ["note"] = text });
            }
            await tx.CommitAsync();
            return Results.NoContent();
        });
    }

    /// <summary>الإجراءات بلا محتوى: إعادة، اعتماد، موافقة، إعادة فتح.</summary>
    private static async Task<IResult> Act(HttpContext ctx, int id, string action, string? reason)
    {
        await using var db = await Open();
        var me = await Me(ctx, db);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var r = await LoadRecord(db, id, tx);
        if (action != "reopen") await RequirePlanningOpen(db, r, tx);
        var roles = await RolesFor(db, me, r, tx);
        var allowed = action switch
        {
            "return" or "approve" => roles.Manager,
            "consent" => roles.Employee,
            "reopen" => roles.Specialist,
            _ => false,
        };
        if (!allowed) throw Forbidden();
        if (action == "approve")
        {
            var form = await CurrentAsRequest(db, id, tx);
            var issues = PlanRules.Check(await RulesContext(db, r, tx), form.Goals!, form.DevPlan!);
            if (issues.Any(i => i.Blocking)) throw new RuleException(issues);
        }
        var name = await EmployeeName(db, r.EmployeeId, tx);
        await Transition(db, tx, me, r, action, roles.ManagerActingFor, Clean(reason));
        var label = action switch { "return" => "إعادة الأهداف للموظف", "approve" => "اعتماد المدير للأهداف", "consent" => "موافقة الموظف على الأهداف", _ => "إعادة فتح سجل التخطيط" };
        await Audit(db, tx, me, label, "plan", id, name, reason: Clean(reason));
        switch (action)
        {
            case "return": await Notify.Planning(db, tx, "NT-02R", r, r.EmployeeId, new() { ["note"] = Clean(reason) }); break;
            case "approve": await Notify.Planning(db, tx, "NT-02E", r, r.EmployeeId); break;
            case "consent": await Notify.Planning(db, tx, "NT-02A", r, r.EmployeeId); break;
        }
        await tx.CommitAsync();
        return Results.Ok(new { state = (await LoadRecord(db, id)).State });
    }

    /// <summary>
    /// ينفّذ انتقالاً مسموحاً في WfTransitions، ويضبط الطوابع الزمنية، ويسجّله في WfLog.
    /// الاعتماد النهائي (موافقة أو انقضاء المهلة) يحفظ إصداراً من الأهداف (BR-CHG-04).
    /// </summary>
    public static async Task Transition(SqlConnection db, IDbTransaction tx, Session? me, RecordRow r, string action, int? onBehalfOf, string note)
    {
        var t = await db.QuerySingleOrDefaultAsync<(string ToState, bool RequiresReason, string Name)>(
            "SELECT ToState, RequiresReason, Name FROM dbo.WfTransitions WHERE Stage = 'planning' AND Action = @action AND FromState = @from",
            new { action, from = r.State }, tx);
        if (t.ToState is null) throw Bad("هذا الإجراء غير متاح في حالة السجل الحالية.");
        if (t.RequiresReason && note == "") throw Bad("اكتب السبب؛ الإعادة وإعادة الفتح تتطلبان سبباً (BR-WF-01).");
        var now = AppClock.UtcNow;
        var approvedNow = t.ToState == "approved";
        await db.ExecuteAsync(@"UPDATE dbo.CycleEmployees SET [State] = @to, StateAt = @now,
 ManagerApprovedAt = CASE WHEN @action = 'approve' THEN @now WHEN @to = 'awaiting_manager' THEN NULL ELSE ManagerApprovedAt END,
 ApprovedAt = CASE WHEN @approved = 1 THEN @now WHEN @to <> 'approved' THEN NULL ELSE ApprovedAt END,
 AutoApproved = CASE WHEN @action = 'auto_approve' THEN 1 WHEN @approved = 1 THEN 0 ELSE AutoApproved END,
 PlanVersion = PlanVersion + CASE WHEN @approved = 1 THEN 1 ELSE 0 END WHERE Id = @id",
            new { id = r.Id, to = t.ToState, now, action, approved = approvedNow ? 1 : 0 }, tx);
        await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, OnBehalfOfEmployeeId, Note, At)
 VALUES (@id, 'planning', @action, @from, @to, @u, @behalf, @note, @now)",
            new { id = r.Id, action, from = r.State, to = t.ToState, u = me?.UserId, behalf = onBehalfOf, note, now }, tx);
        if (approvedNow)
        {
            var version = r.PlanVersion + 1;
            var snap = JsonSerializer.Serialize(await Snapshot(db, r.Id, tx), Json);
            await db.ExecuteAsync("INSERT INTO dbo.PlanVersions (CycleEmployeeId, VersionNo, Snapshot, Reason, ApprovedBy) VALUES (@id, @version, @snap, @reason, @u)",
                new { id = r.Id, version, snap, reason = action == "auto_approve" ? "اعتماد بانقضاء مهلة موافقة الموظف (BR-PLN-14)" : "اعتماد التخطيط بموافقة الموظف", u = me?.UserId }, tx);
        }
        r.State = t.ToState;
    }

    private static async Task RequirePlanningOpen(SqlConnection db, RecordRow r, IDbTransaction tx)
    {
        var (status, open) = await db.QuerySingleAsync<(string, bool)>(
            "SELECT c.[Status], CAST(ISNULL(p.IsOpen, 0) AS BIT) FROM dbo.Cycles c LEFT JOIN dbo.CyclePhases p ON p.CycleId = c.Id AND p.Code = 'planning' WHERE c.Id = @id", new { id = r.CycleId }, tx);
        if (status != "open" || !open) throw Bad("مرحلة تخطيط الأداء غير مفتوحة.");
        if (!r.IsIncluded) throw Bad("هذا الموظف غير مشمول في الدورة.");
        if (r.State == "not_required") throw Bad("لا يتطلب سجل هذا الموظف نموذج تخطيط.");
    }

    public static async Task<PlanRules.Context> RulesContext(SqlConnection db, RecordRow r, IDbTransaction? tx)
    {
        using var g = await db.QueryMultipleAsync(@"
SELECT CycleId, MinGoals, MaxGoals, MinGoalWeight, MaxGoalWeight, MinQualGoals, MinGoalMonths, ConsentDays, ConsentReminderDay, ActionReminderDays, NewHirePlanDays, DirectChangeUntil, GoalTextMax, DevGoalMax, DevMethodsMax FROM dbo.CycleSettings WHERE CycleId = @c;
SELECT Code, Name, HasGoals, HasStandards, IsLeader, SortOrder FROM dbo.JobLevels WHERE CycleId = @c AND Code = @l;
SELECT [Year] FROM dbo.Cycles WHERE Id = @c;
SELECT Id FROM dbo.QualGoals WHERE CycleId = @c AND IsActive = 1;
SELECT k.Id FROM dbo.DeptKpis k JOIN dbo.Employees e ON e.Id = @emp WHERE k.CycleId = @c AND k.IsActive = 1 AND k.ExecDeptId = e.ExecDeptId AND (k.DepartmentId IS NULL OR k.DepartmentId = e.DepartmentId);
SELECT CompetencyId FROM dbo.RecordCompetencies WHERE CycleEmployeeId = @r;
SELECT Id, CompetencyId FROM dbo.CompetencyElements WHERE IsActive = 1;
SELECT Code FROM dbo.ListItems WHERE ListCode = 'dev_method' AND IsActive = 1;
SELECT Code FROM dbo.ListItems WHERE ListCode = 'dev_priority' AND IsActive = 1;",
            new { c = r.CycleId, l = r.LevelCode, emp = r.EmployeeId, r = r.Id }, tx);
        var settings = await g.ReadSingleAsync<SettingsRow>();
        var level = await g.ReadSingleOrDefaultAsync<LevelRow>() ?? throw Bad("لم يُحدَّد المستوى الوظيفي لهذا الموظف. راجع مختص إدارة الأداء.");
        var year = await g.ReadSingleAsync<int>();
        var qual = (await g.ReadAsync<int>()).ToHashSet();
        var kpis = (await g.ReadAsync<int>()).ToHashSet();
        var comps = (await g.ReadAsync<int>()).ToHashSet();
        var elems = (await g.ReadAsync<(int Id, int CompetencyId)>()).ToDictionary(x => x.Id, x => x.CompetencyId);
        var methods = (await g.ReadAsync<string>()).ToHashSet();
        var prios = (await g.ReadAsync<string>()).ToHashSet();
        return new PlanRules.Context(settings, level, r, year, qual, kpis, comps, elems, methods, prios);
    }

    public static async Task WriteGoals(SqlConnection db, IDbTransaction tx, int id, List<GoalReq> goals, bool hasGoals)
    {
        await db.ExecuteAsync("DELETE FROM dbo.Goals WHERE CycleEmployeeId = @id", new { id }, tx);
        if (!hasGoals) return;
        var i = 0;
        foreach (var g in goals)
        {
            i++;
            var qual = g.Kind == "qual";
            var gid = await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.Goals (CycleEmployeeId, Kind, SortOrder, [Text], KpiId, QualGoalId, TargetType, TargetValue, Direction, Formula, DataSource, StartDate, EndDate, Weight, Details)
 OUTPUT INSERTED.Id VALUES (@id, @kind, @i, @text, @kpi, @qid, @tt, @tv, @dir, @formula, @source, @start, @end, @weight, @details)",
                new
                {
                    id, kind = qual ? "qual" : "smart", i, text = Clean(g.Text), kpi = qual ? null : g.KpiId, qid = qual ? g.QualGoalId : null,
                    tt = qual ? null : g.TargetType, tv = qual ? null : g.TargetValue, dir = qual ? null : g.Direction,
                    formula = qual ? "" : Trunc(Clean(g.Formula), 500), source = qual ? "" : Trunc(Clean(g.DataSource), 300),
                    start = g.StartDate, end = g.EndDate, weight = g.Weight, details = Trunc((g.Details ?? "").Trim(), 1000),
                }, tx);
            var j = 0;
            foreach (var o in (g.Outcomes ?? []).Where(o => Clean(o.Outcome) != ""))
                await db.ExecuteAsync("INSERT INTO dbo.GoalOutcomeMap (GoalId, SortOrder, Outcome, [Level]) VALUES (@gid, @j, @o, @l)",
                    new { gid, j = ++j, o = Trunc(Clean(o.Outcome), 200), l = Math.Clamp(o.Level, 1, 5) }, tx);
        }
    }

    private static async Task WriteDev(SqlConnection db, IDbTransaction tx, int id, List<DevItemReq> dev)
    {
        await db.ExecuteAsync("DELETE FROM dbo.DevPlanItems WHERE CycleEmployeeId = @id", new { id }, tx);
        var i = 0;
        foreach (var d in dev)
            await db.ExecuteAsync(@"INSERT INTO dbo.DevPlanItems (CycleEmployeeId, SortOrder, CompetencyId, ElementId, CurrentMastery, TargetMastery, Priority, DevGoal, Methods, Activity, Measure, TargetQuarter, Resources)
 VALUES (@id, @i, @c, @e, @cur, @tgt, @p, @goal, @methods, @act, @measure, @q, @res)",
                new
                {
                    id, i = ++i, c = d.CompetencyId, e = d.ElementId, cur = d.CurrentMastery, tgt = d.TargetMastery, p = d.Priority,
                    goal = Trunc(Clean(d.DevGoal), 100), methods = string.Join(',', (d.Methods ?? []).Select(m => m.Trim()).Where(m => m != "").Distinct()),
                    act = Trunc(Clean(d.Activity), 500), measure = Trunc(Clean(d.Measure), 300), q = d.TargetQuarter, res = Trunc(Clean(d.Resources), 300),
                }, tx);
    }

    private static string Trunc(string s, int max) => s.Length > max ? s[..max] : s;

    /// <summary>لقطة الأهداف وخطة التطوير كما هي محفوظة، للسجل والتدقيق.</summary>
    public static async Task<object> Snapshot(SqlConnection db, int id, IDbTransaction? tx)
    {
        var req = await CurrentAsRequest(db, id, tx);
        return new { goals = req.Goals, devPlan = req.DevPlan };
    }

    public static async Task<PlanReq> CurrentAsRequest(SqlConnection db, int id, IDbTransaction? tx)
    {
        using var g = await db.QueryMultipleAsync(@"
SELECT Id, Kind, SortOrder, [Text], KpiId, QualGoalId, TargetType, TargetValue, Direction, Formula, DataSource, StartDate, EndDate, Weight, Details FROM dbo.Goals WHERE CycleEmployeeId = @id ORDER BY SortOrder;
SELECT m.GoalId, m.SortOrder, m.Outcome, m.[Level] FROM dbo.GoalOutcomeMap m JOIN dbo.Goals g ON g.Id = m.GoalId WHERE g.CycleEmployeeId = @id ORDER BY m.GoalId, m.SortOrder;
SELECT Id, SortOrder, CompetencyId, ElementId, CurrentMastery, TargetMastery, Priority, DevGoal, Methods, Activity, Measure, TargetQuarter, Resources FROM dbo.DevPlanItems WHERE CycleEmployeeId = @id ORDER BY SortOrder;",
            new { id }, tx);
        var goals = (await g.ReadAsync<GoalRow>()).ToList();
        var outs = (await g.ReadAsync<OutcomeRow>()).ToLookup(o => o.GoalId);
        var dev = (await g.ReadAsync<DevItemRow>()).ToList();
        return new PlanReq(
            goals.Select(x => new GoalReq(x.Kind, x.Text, x.KpiId, x.QualGoalId, x.TargetType, x.TargetValue, x.Direction, x.Formula, x.DataSource, x.StartDate, x.EndDate, x.Weight, x.Details,
                outs[x.Id].Select(o => new OutcomeReq(o.Outcome, o.Level)).ToList())).ToList(),
            dev.Select(d => new DevItemReq(d.CompetencyId, d.ElementId, d.CurrentMastery, d.TargetMastery, d.Priority, d.DevGoal,
                d.Methods.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(), d.Activity, d.Measure, d.TargetQuarter, d.Resources)).ToList(),
            false);
    }

    public static Task<string> EmployeeName(SqlConnection db, int id, IDbTransaction? tx) =>
        db.ExecuteScalarAsync<string>("SELECT FullName FROM dbo.Employees WHERE Id = @id", new { id }, tx)!;

    /// <summary>النموذج الكامل للعرض: الموظف، المستوى وعناصره، الأهداف، الجدارات بمؤشراتها، خطة التطوير، الملاحظات، السجل، والصلاحيات.</summary>
    private static async Task<object> Form(SqlConnection db, Session me, RecordRow r, Roles roles)
    {
        using var g = await db.QueryMultipleAsync(@"
SELECT e.Id, e.EmployeeNo, e.FullName, e.JobTitle, e.GradeCode, e.ExecDeptId, e.DepartmentId, e.HireDate, m.FullName AS ManagerName, x.ShortName AS ExecDeptName, d.Name AS DepartmentName
 FROM dbo.Employees e LEFT JOIN dbo.Employees m ON m.Id = @mgr LEFT JOIN dbo.ExecDepts x ON x.Id = e.ExecDeptId LEFT JOIN dbo.Departments d ON d.Id = e.DepartmentId WHERE e.Id = @emp;
SELECT Code, Name, HasGoals, HasStandards, IsLeader, SortOrder FROM dbo.JobLevels WHERE CycleId = @c AND Code = @l;
SELECT LevelCode, Code, Name, Weight, MaxScore, Source, SortOrder FROM dbo.LevelElements WHERE CycleId = @c AND LevelCode = @l ORDER BY SortOrder;
SELECT rc.CompetencyId AS Id, c.Kind, c.Name, c.Definition, rc.Mastery FROM dbo.RecordCompetencies rc JOIN dbo.Competencies c ON c.Id = rc.CompetencyId WHERE rc.CycleEmployeeId = @r ORDER BY c.Kind, c.SortOrder;
SELECT el.Id, el.CompetencyId, el.Name, el.SortOrder, i.[Text] AS Indicator FROM dbo.CompetencyElements el JOIN dbo.RecordCompetencies rc ON rc.CompetencyId = el.CompetencyId AND rc.CycleEmployeeId = @r
 LEFT JOIN dbo.ElementIndicators i ON i.ElementId = el.Id AND i.Mastery = rc.Mastery WHERE el.IsActive = 1 ORDER BY el.CompetencyId, el.SortOrder;
SELECT Id, Name, SortOrder FROM dbo.PerfStandards WHERE IsActive = 1 ORDER BY SortOrder;
SELECT StandardId, [Level], [Text] FROM dbo.PerfStandardLevels ORDER BY StandardId, [Level];
SELECT q.Id, q.Axis, q.Title, q.Description, q.IsInterim FROM dbo.QualGoals q WHERE q.CycleId = @c AND q.IsActive = 1 ORDER BY q.SortOrder;
SELECT k.Id, k.Code, k.Name, k.Kind, k.Unit, k.Target, k.Direction FROM dbo.DeptKpis k JOIN dbo.Employees e ON e.Id = @emp
 WHERE k.CycleId = @c AND k.IsActive = 1 AND k.ExecDeptId = e.ExecDeptId AND (k.DepartmentId IS NULL OR k.DepartmentId = e.DepartmentId) ORDER BY k.Kind, k.Code, k.Name;
SELECT c.Id, c.Kind, c.[Text], c.CreatedAt, u.DisplayName AS Author, c.SeenAt FROM dbo.RecordComments c JOIN dbo.Users u ON u.Id = c.AuthorUserId WHERE c.CycleEmployeeId = @r ORDER BY c.Id;
SELECT l.Id, l.Stage, l.Action, l.FromState, l.ToState, l.Note, l.At, ISNULL(u.DisplayName, N'النظام') AS Actor, b.FullName AS OnBehalfOf FROM dbo.WfLog l
 LEFT JOIN dbo.Users u ON u.Id = l.ActorUserId LEFT JOIN dbo.Employees b ON b.Id = l.OnBehalfOfEmployeeId WHERE l.CycleEmployeeId = @r AND (l.Stage <> 'lowperf' OR @priv = 1) ORDER BY l.Id;
SELECT ConsentDays FROM dbo.CycleSettings WHERE CycleId = @c;
SELECT ClosesOn FROM dbo.CyclePhases WHERE CycleId = @c AND Code = 'planning';",
            new { emp = r.EmployeeId, mgr = r.ManagerId, c = r.CycleId, l = r.LevelCode, r = r.Id,
                priv = !roles.Employee && (roles.Manager || roles.NextLevel || me.Has("specialist", "hr_exec", "admin")) ? 1 : 0 });
        var employee = await g.ReadSingleAsync();
        var level = await g.ReadSingleOrDefaultAsync<LevelRow>();
        var elements = await g.ReadAsync<ElementRow>();
        var comps = (await g.ReadAsync<CompRow>()).ToList();
        var elems = (await g.ReadAsync<ElemRow>()).ToList();
        var standards = (await g.ReadAsync<StdRow>()).ToList();
        var stdLevels = (await g.ReadAsync<StdLevelRow>()).ToList();
        var qual = await g.ReadAsync();
        var kpis = await g.ReadAsync();
        var comments = await g.ReadAsync();
        var log = await g.ReadAsync();
        var consentDays = await g.ReadSingleAsync<int>();
        var closes = await g.ReadSingleOrDefaultAsync<DateTime?>();
        var current = await CurrentAsRequest(db, r.Id, null);

        DateTime? consentDeadline = null;
        if (r.State == "awaiting_consent" && r.ManagerApprovedAt is DateTime ma)
            consentDeadline = WorkDays.Add(DateOnly.FromDateTime(ma.AddHours(3)), consentDays, await WorkDays.Holidays(db)).ToDateTime(TimeOnly.MinValue);

        var editable = (roles.Employee && EditableByEmployee.Contains(r.State)) || (roles.Manager && (r.State == "awaiting_manager" || EditableByEmployee.Contains(r.State)));
        List<Issue> issues = [];
        if (level is not null)
        {
            var ctx = await RulesContext(db, r, null);
            issues = PlanRules.Check(ctx, current.Goals!, current.DevPlan!).Concat(PlanRules.Hints(current.Goals!)).ToList();
        }
        return new
        {
            record = r, employee, level, elements,
            competencies = comps.Select(c => new { c.Id, c.Kind, c.Name, c.Definition, c.Mastery, elements = elems.Where(e => e.CompetencyId == c.Id).Select(e => new { e.Id, e.Name, e.Indicator }) }),
            standards = level?.HasStandards == true ? standards.Select(s => new { s.Id, s.Name, levels = stdLevels.Where(l => l.StandardId == s.Id).Select(l => new { l.Level, l.Text }) }) : null,
            qualBank = level?.IsLeader == true ? qual : null,
            kpis, goals = current.Goals, devPlan = current.DevPlan, comments, log, issues, consentDeadline, planningClosesOn = r.PlanDueDate ?? closes,
            change = await Changes.Info(db, me, r, roles, level?.HasGoals == true),
            versions = await Changes.Versions(db, r.Id),
            checkIns = await Changes.CheckIns(db, r, roles),
            midyear = await Midyear.Info(db, me, r, roles),
            yearend = await Yearend.Info(db, me, r, roles),
            grievance = await Grievance.Info(db, me, r),
            special = new { r.SpecialCase, r.SickLeaveDays, r.WorkedDays, r.Frozen, r.RewardEligible, canManage = me.Has("specialist") },
            can = new
            {
                edit = editable,
                submit = roles.Employee && EditableByEmployee.Contains(r.State),
                approve = roles.Manager && r.State == "awaiting_manager",
                @return = roles.Manager && r.State == "awaiting_manager",
                consent = roles.Employee && r.State == "awaiting_consent",
                comment = roles.NextLevel || roles.Manager || roles.Employee || roles.Specialist,
                nextLevel = roles.NextLevel,
                reopen = roles.Specialist && r.State is "approved" or "awaiting_consent",
                actingFor = roles.ManagerActingFor,
            },
        };
    }

    public sealed class CompRow { public int Id { get; set; } public string Kind { get; set; } = ""; public string Name { get; set; } = ""; public string Definition { get; set; } = ""; public int Mastery { get; set; } }
    public sealed class ElemRow { public int Id { get; set; } public int CompetencyId { get; set; } public string Name { get; set; } = ""; public int SortOrder { get; set; } public string? Indicator { get; set; } }
    public sealed class StdRow { public int Id { get; set; } public string Name { get; set; } = ""; public int SortOrder { get; set; } }
    public sealed class StdLevelRow { public int StandardId { get; set; } public int Level { get; set; } public string Text { get; set; } = ""; }

    public sealed class ComplianceRow
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string FullName { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public int? ExecDeptId { get; set; }
        public int? DepartmentId { get; set; }
        public string State { get; set; } = "";
        public DateTime StateAt { get; set; }
        public DateTime? PlanDueDate { get; set; }
        public string? ManagerName { get; set; }
        public int? ManagerId { get; set; }
        public bool Late { get; set; }
    }
}

/// <summary>رفض بقائمة مخالفات القواعد، يُعاد للواجهة بالرمز 422.</summary>
public sealed class RuleException(List<Issue> issues) : ApiException(422, string.Join(" ", issues.Where(i => i.Blocking).Select(i => i.Rule + ": " + i.Message)))
{
    public List<Issue> Issues { get; } = issues;
}
