using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

public record ModelReq(decimal Max5Pct, decimal Max4Pct, decimal Max12Pct, string? Justification);
public record UnitReq(string? Name, List<string>? Keys);
public record TeamMemberReq(int UserId, string? Role);
public record TeamReq(List<TeamMemberReq>? Members);
public record DeptSeatReq(int ExecDeptId, int Seats4, int Seats5, string? Justification);
public record DeptSeatsReq(List<DeptSeatReq>? Rows);
public record PoolRowReq(int UnitId, int Extra4, int Extra5);
public record PoolReq(List<PoolRowReq>? Units);
public record CalibrateReq(int RecordId, int Rating, string? Reason, string? Criterion);
public record CloseUnitReq(List<int>? Attendees, string? Notes);

/// <summary>
/// المعايرة (PR-07): نموذج التصنيف الإجباري يعدّه مختص إدارة الأداء ويوصي به النائب ويعتمده الرئيس التنفيذي (US-22)،
/// ووحدات المعايرة على مستوى القطاع أو الإدارة التنفيذية أو المرتبطين بالرئيس (BR-CAB-03)، والنسب تتحول مقاعد بالتقريب للأسفل
/// وتُجمع الكسور مقاعد شاغرة للرئيس التنفيذي (BR-CAB-04)، والتعديل على التقييم النهائي بسبب ومعيار مفاضلة (BR-CAB-06)،
/// ولا تُغلق وحدة تتجاوز مقاعد 4 أو 5 (BR-CAB-05)، ويُوثّق المحضر عند الإغلاق (BR-CAB-07).
/// </summary>
public static class Calibration
{
    public const int MinUnitSize = 10;
    private static readonly string[] Hr = ["specialist", "hr_exec", "admin"];
    private static readonly string[] Leaders = ["deputy", "ceo", "specialist"];

    public sealed class Member
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeNo { get; set; } = "";
        public string FullName { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public int? SectorId { get; set; }
        public int? ExecDeptId { get; set; }
        public int? DepartmentId { get; set; }
        public string? ManagerName { get; set; }
        public bool ForcedExcluded { get; set; }
        public string? SpecialCase { get; set; }
        public int? SickLeaveDays { get; set; }
        public string? YearendState { get; set; }
        public decimal? Score { get; set; }
        public int? CalcRating { get; set; }
        public int? Rating { get; set; }
        public string? CapReason { get; set; }
        public int? CalibratedRating { get; set; }
        public string? CalibReason { get; set; }
        public string? CalibCriterion { get; set; }
        public int? FinalRating { get; set; }
        public int? UnitId { get; set; }
        public bool Counted => !ForcedExcluded;
        public int? Effective => CalibratedRating ?? Rating;
    }

    private sealed class UnitRow
    {
        public int Id { get; set; }
        public int CycleId { get; set; }
        public string Name { get; set; } = "";
        public string State { get; set; } = "";
        public int Extra4 { get; set; }
        public int Extra5 { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public string? Minutes { get; set; }
    }

    public sealed record Model(decimal Max5Pct, decimal Max4Pct, decimal Max12Pct, string Justification, string State);

    private static Task<Model> LoadModel(SqlConnection db, int cycleId, IDbTransaction? tx) =>
        db.QuerySingleAsync<Model>("SELECT Max5Pct, Max4Pct, Max12Pct, ModelJustification AS Justification, ModelState AS State FROM dbo.CycleSettings WHERE CycleId = @cycleId", new { cycleId }, tx);

    private static string KeyFor(Member m, ISet<string> keys) =>
        m.ExecDeptId is int x && keys.Contains($"exec:{x}") ? $"exec:{x}" : m.SectorId is int s ? $"sector:{s}" : "ceo";

    /// <summary>المشمولون بالمعايرة: تخطيطهم معتمد، وليسوا تقييماً داخلياً (SC-03)، ولم تنته خدمتهم (BR-INT-02)، مسندين إلى وحداتهم.</summary>
    public static async Task<List<Member>> Members(SqlConnection db, int cycleId, IDbTransaction? tx)
    {
        var rows = (await db.QueryAsync<Member>(@"SELECT r.Id, r.EmployeeId, e.EmployeeNo, e.FullName, e.JobTitle, e.SectorId, e.ExecDeptId, e.DepartmentId, m.FullName AS ManagerName,
 r.ForcedExcluded, r.SpecialCase, r.SickLeaveDays, v.[State] AS YearendState, v.Score, v.CalcRating, v.Rating, v.CapReason, v.CalibratedRating, v.CalibReason, v.CalibCriterion, v.FinalRating
 FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId LEFT JOIN dbo.Employees m ON m.Id = r.ManagerId LEFT JOIN dbo.YearendReviews v ON v.CycleEmployeeId = r.Id
 WHERE r.CycleId = @cycleId AND r.IsIncluded = 1 AND r.[State] = 'approved' AND r.InternalOnly = 0 AND r.Frozen = 0 AND e.ServiceStatus <> 'ended'", new { cycleId }, tx)).ToList();
        var scopes = (await db.QueryAsync<(int UnitId, string ScopeKey)>(@"SELECT s.UnitId, s.ScopeKey FROM dbo.CalUnitScopes s JOIN dbo.CalUnits u ON u.Id = s.UnitId WHERE u.CycleId = @cycleId",
            new { cycleId }, tx)).ToDictionary(x => x.ScopeKey, x => x.UnitId);
        var keys = scopes.Keys.ToHashSet();
        foreach (var m in rows) m.UnitId = scopes.TryGetValue(KeyFor(m, keys), out var u) ? u : null;
        return rows;
    }

    public static async Task<bool> IsTeamMemberFor(SqlConnection db, int userId, RecordRow r, IDbTransaction? tx)
    {
        // BR-ROL-03: فريق المعايرة يرى وحدته فقط، وخلال فترة المعايرة فقط
        var units = (await db.QueryAsync<int>("SELECT t.UnitId FROM dbo.CalUnitTeam t JOIN dbo.CalUnits u ON u.Id = t.UnitId WHERE t.UserId = @userId AND u.CycleId = @c AND u.[State] = 'in_session'",
            new { userId, c = r.CycleId }, tx)).ToHashSet();
        if (units.Count == 0) return false;
        return (await Members(db, r.CycleId, tx)).Any(m => m.Id == r.Id && m.UnitId is int u && units.Contains(u));
    }

    // ---------------------------------------------------------------- المقاعد والتوزيع
    public sealed record Seats(int N, int Seats4, int Seats5, decimal Frac4, decimal Frac5, int Used4, int Used5, int Low, decimal LowLimit);

    /// <summary>BR-CAB-04: المقاعد بالتقريب للأسفل من العدد المرجعي (المشمولون بالتصنيف فقط — BR-CAB-01)، مضافاً إليها ما وزّعه الرئيس التنفيذي.</summary>
    public static Seats SeatsFor(IReadOnlyList<Member> members, Model model, int extra4, int extra5)
    {
        var counted = members.Where(m => m.Counted).ToList();
        var n = counted.Count;
        var raw5 = n * model.Max5Pct / 100m;
        var raw4 = n * model.Max4Pct / 100m;
        return new(n, (int)Math.Floor(raw4) + extra4, (int)Math.Floor(raw5) + extra5, raw4 - Math.Floor(raw4), raw5 - Math.Floor(raw5),
            counted.Count(m => m.Effective == 4), counted.Count(m => m.Effective == 5), counted.Count(m => m.Effective is 1 or 2), n * model.Max12Pct / 100m);
    }

    private static object Distribution(IEnumerable<Member> ms, Func<Member, int?> f) =>
        Enumerable.Range(1, 5).Select(l => new { rating = l, count = ms.Count(m => f(m) == l) }).ToList();

    private static async Task<UnitRow> LoadUnit(SqlConnection db, int uid, IDbTransaction? tx) =>
        await db.QuerySingleOrDefaultAsync<UnitRow>("SELECT Id, CycleId, Name, [State], Extra4, Extra5, StartedAt, ClosedAt, Minutes FROM dbo.CalUnits WHERE Id = @uid", new { uid }, tx)
        ?? throw NotFound("الوحدة غير موجودة.");

    private static async Task<bool> ReleaseApproved(SqlConnection db, int cycleId, IDbTransaction? tx) =>
        await db.ExecuteScalarAsync<string?>("SELECT [State] FROM dbo.CycleRelease WHERE CycleId = @cycleId", new { cycleId }, tx) == "approved";

    private static async Task<List<(int UserId, string Role, string Name, int? EmployeeId, bool IsHr)>> Team(SqlConnection db, int uid, IDbTransaction? tx) =>
        (await db.QueryAsync<(int UserId, string Role, string Name, int? EmployeeId, bool IsHr)>(@"SELECT t.UserId, t.[Role], u.DisplayName, u.EmployeeId,
 CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.UserRoles x WHERE x.UserId = u.Id AND x.RoleCode IN ('specialist', 'hr_exec')) THEN 1 ELSE 0 END AS BIT)
 FROM dbo.CalUnitTeam t JOIN dbo.Users u ON u.Id = t.UserId WHERE t.UnitId = @uid ORDER BY CASE t.[Role] WHEN 'chair' THEN 0 WHEN 'hr' THEN 1 ELSE 2 END, u.DisplayName", new { uid }, tx)).ToList();

    /// <summary>الكسور المتبقية من كل الوحدات مقاعد شاغرة تحت تصرف الرئيس التنفيذي، ناقصاً ما وُزّع منها.</summary>
    private static (int Pool4, int Pool5, int Used4, int Used5) Pool(IEnumerable<(Seats S, int Extra4, int Extra5)> units)
    {
        var list = units.ToList();
        return ((int)Math.Floor(list.Sum(u => u.S.Frac4)), (int)Math.Floor(list.Sum(u => u.S.Frac5)), list.Sum(u => u.Extra4), list.Sum(u => u.Extra5));
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/calibration/{cycleId:int}", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var myUnits = (await db.QueryAsync<int>("SELECT UnitId FROM dbo.CalUnitTeam WHERE UserId = @u", new { u = me.UserId })).ToHashSet();
            if (!me.Has([.. Hr, "deputy", "ceo"]) && myUnits.Count == 0) throw Forbidden();
            var model = await LoadModel(db, cycleId, null);
            var members = await Members(db, cycleId, null);
            var units = (await db.QueryAsync<UnitRow>("SELECT Id, CycleId, Name, [State], Extra4, Extra5, StartedAt, ClosedAt, Minutes FROM dbo.CalUnits WHERE CycleId = @cycleId ORDER BY Id", new { cycleId })).ToList();
            var keys = (await db.QueryAsync<(int UnitId, string ScopeKey)>("SELECT s.UnitId, s.ScopeKey FROM dbo.CalUnitScopes s JOIN dbo.CalUnits u ON u.Id = s.UnitId WHERE u.CycleId = @cycleId", new { cycleId })).ToLookup(x => x.UnitId, x => x.ScopeKey);
            var list = new List<object>();
            var seatRows = new List<(Seats, int, int)>();
            foreach (var u in units)
            {
                var ms = members.Where(m => m.UnitId == u.Id).ToList();
                var seats = SeatsFor(ms, model, u.Extra4, u.Extra5);
                seatRows.Add((seats, u.Extra4, u.Extra5));
                list.Add(new
                {
                    u.Id, u.Name, u.State, u.Extra4, u.Extra5, keys = keys[u.Id], members = ms.Count, seats, pending = ms.Count(m => m.YearendState != "approved"),
                    before = Distribution(ms.Where(m => m.Counted), m => m.Rating), after = Distribution(ms.Where(m => m.Counted), m => m.Effective),
                    team = (await Team(db, u.Id, null)).Select(t => new { t.UserId, t.Role, t.Name, t.IsHr }), mine = myUnits.Contains(u.Id),
                });
            }
            var pool = Pool(seatRows);
            var unassigned = members.Where(m => m.UnitId is null).Select(m => new { m.Id, m.FullName, m.SectorId, m.ExecDeptId }).ToList();
            return Results.Ok(new { model, units = list, pool = new { pool.Pool4, pool.Pool5, pool.Used4, pool.Used5 }, unassigned, released = await ReleaseApproved(db, cycleId, null) });
        });

        // المستخدمون المتاحون لعضوية فرق المعايرة
        api.MapGet("/calibration/users", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            await Me(ctx, db, Leaders);
            var users = (await db.QueryAsync<(int Id, string DisplayName, string? JobTitle)>(@"SELECT u.Id, u.DisplayName, e.JobTitle FROM dbo.Users u LEFT JOIN dbo.Employees e ON e.Id = u.EmployeeId
 WHERE u.IsActive = 1 ORDER BY u.DisplayName")).ToList();
            var roles = (await db.QueryAsync<(int UserId, string RoleCode)>("SELECT UserId, RoleCode FROM dbo.UserRoles")).ToLookup(x => x.UserId, x => x.RoleCode);
            return Results.Ok(users.Select(u => new { u.Id, name = u.DisplayName, u.JobTitle, roles = roles[u.Id], isHr = roles[u.Id].Any(r => r is "specialist" or "hr_exec") }));
        });

        // US-22: نموذج التصنيف الإجباري ومبرراته
        api.MapPut("/calibration/{cycleId:int}/model", async (HttpContext ctx, int cycleId, ModelReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            if (req.Max5Pct is < 0 or > 100 || req.Max4Pct is < 0 or > 100 || req.Max12Pct is < 0 or > 100 || req.Max5Pct + req.Max4Pct + req.Max12Pct > 100)
                throw Bad("النسب غير صحيحة؛ مجموع حدود (5) و(4) و(1-2) لا يتجاوز 100%.");
            var just = (req.Justification ?? "").Trim();
            if (just == "") throw Bad("اكتب مبررات النموذج: الأداء المؤسسي، والميزانية، والدوران الوظيفي (US-22).");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            if (await ReleaseApproved(db, cycleId, tx)) throw Bad("اعتُمدت النتائج؛ لا يتغير النموذج (BR-REL-03).");
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.CalUnits WHERE CycleId = @cycleId AND [State] <> 'draft'", new { cycleId }, tx) > 0)
                throw Bad("بدأت معايرة إحدى الوحدات؛ لا يتغير النموذج بعدها.");
            var before = await LoadModel(db, cycleId, tx);
            await db.ExecuteAsync(@"UPDATE dbo.CycleSettings SET Max5Pct = @a, Max4Pct = @b, Max12Pct = @c, ModelJustification = @just, ModelState = 'draft',
 ModelRecommendedBy = NULL, ModelRecommendedAt = NULL, ModelApprovedBy = NULL, ModelApprovedAt = NULL WHERE CycleId = @cycleId",
                new { a = req.Max5Pct, b = req.Max4Pct, c = req.Max12Pct, just, cycleId }, tx);
            await Audit(db, tx, me, "إعداد نموذج التصنيف الإجباري", "cycle", cycleId, before: before, after: req);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        api.MapPost("/calibration/{cycleId:int}/model/{op}", async (HttpContext ctx, int cycleId, string op) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, op == "recommend" ? "deputy" : "ceo");
            var (from, to, col) = op switch
            {
                "recommend" => ("draft", "recommended", "Recommended"),
                "approve" => ("recommended", "approved", "Approved"),
                _ => throw NotFound("الإجراء غير معروف."),
            };
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var model = await LoadModel(db, cycleId, tx);
            if (model.State != from) throw Bad(op == "recommend" ? "النموذج ليس مسودة." : "لم يُوصَ بالنموذج بعد.");
            if (model.Justification == "") throw Bad("النموذج بلا مبررات.");
            await db.ExecuteAsync($"UPDATE dbo.CycleSettings SET ModelState = @to, Model{col}By = @u, Model{col}At = @now WHERE CycleId = @cycleId", new { to, u = me.UserId, now = AppClock.UtcNow, cycleId }, tx);
            await Audit(db, tx, me, op == "recommend" ? "التوصية بنموذج التصنيف الإجباري" : "اعتماد نموذج التصنيف الإجباري", "cycle", cycleId, after: model);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // US-23: إنشاء الوحدات (آلياً بالقطاع والمرتبطين بالرئيس، أو بمفاتيح محددة) ودمجها وحذف المسودة
        api.MapPost("/calibration/{cycleId:int}/units/generate", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var members = await Members(db, cycleId, tx);
            var groups = members.Where(m => m.UnitId is null).GroupBy(m => m.SectorId is int s ? $"sector:{s}" : "ceo").ToList();
            foreach (var g in groups)
            {
                var name = g.Key == "ceo" ? "الإدارات المرتبطة بالرئيس التنفيذي"
                    : await db.ExecuteScalarAsync<string>("SELECT Name FROM dbo.Sectors WHERE Id = @id", new { id = int.Parse(g.Key[7..]) }, tx) ?? g.Key;
                await CreateUnit(db, tx, cycleId, name, [g.Key]);
            }
            await Audit(db, tx, me, "إنشاء وحدات المعايرة آلياً", "cycle", cycleId, after: groups.Select(g => g.Key));
            await tx.CommitAsync();
            return Results.Ok(new { created = groups.Count });
        });

        api.MapPost("/calibration/{cycleId:int}/units", async (HttpContext ctx, int cycleId, UnitReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            var name = Clean(req.Name);
            var keys = (req.Keys ?? []).Select(k => k.Trim()).Where(k => System.Text.RegularExpressions.Regex.IsMatch(k, @"^(sector:\d+|exec:\d+|ceo)$")).Distinct().ToList();
            if (name == "" || keys.Count == 0) throw Bad("اكتب اسم الوحدة ونطاقها.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.CalUnitScopes s JOIN dbo.CalUnits u ON u.Id = s.UnitId WHERE u.CycleId = @cycleId AND s.ScopeKey IN @keys", new { cycleId, keys }, tx) > 0)
                throw Bad("أحد النطاقات مسند لوحدة أخرى.");
            var id = await CreateUnit(db, tx, cycleId, name, keys);
            await Audit(db, tx, me, "إنشاء وحدة معايرة", "calunit", id, name, after: keys);
            await tx.CommitAsync();
            return Results.Ok(new { id });
        });

        api.MapPost("/calibration/units/{uid:int}/merge/{into:int}", async (HttpContext ctx, int uid, int into) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var a = await LoadUnit(db, uid, tx);
            var b = await LoadUnit(db, into, tx);
            if (a.CycleId != b.CycleId || a.Id == b.Id) throw Bad("اختر وحدة أخرى في الدورة نفسها.");
            if (a.State != "draft" || b.State != "draft") throw Bad("تُدمج الوحدات قبل بدء معايرتها.");
            await db.ExecuteAsync(@"UPDATE dbo.CalUnitScopes SET UnitId = @into WHERE UnitId = @uid;
DELETE FROM dbo.CalUnitTeam WHERE UnitId = @uid; DELETE FROM dbo.CalUnitDeptSeats WHERE UnitId = @uid; DELETE FROM dbo.CalUnits WHERE Id = @uid;", new { uid, into }, tx);
            await db.ExecuteAsync("UPDATE dbo.CalUnits SET Name = @n WHERE Id = @into", new { n = b.Name + " + " + a.Name, into }, tx);
            await Audit(db, tx, me, "دمج وحدتي معايرة (BR-CAB-03)", "calunit", into, b.Name + " + " + a.Name);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        api.MapDelete("/calibration/units/{uid:int}", async (HttpContext ctx, int uid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var u = await LoadUnit(db, uid, tx);
            if (u.State != "draft") throw Bad("تُحذف الوحدة قبل بدء معايرتها فقط.");
            await db.ExecuteAsync("DELETE FROM dbo.CalUnitScopes WHERE UnitId = @uid; DELETE FROM dbo.CalUnitTeam WHERE UnitId = @uid; DELETE FROM dbo.CalUnitDeptSeats WHERE UnitId = @uid; DELETE FROM dbo.CalUnits WHERE Id = @uid;", new { uid }, tx);
            await Audit(db, tx, me, "حذف وحدة معايرة", "calunit", uid, u.Name);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // فريق المعايرة، ويضم ممثلاً من الموارد البشرية (PR-07 الخطوة 6)
        api.MapPut("/calibration/units/{uid:int}/team", async (HttpContext ctx, int uid, TeamReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Leaders);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var u = await LoadUnit(db, uid, tx);
            if (u.State == "closed") throw Bad("أُغلقت معايرة الوحدة.");
            var members = (req.Members ?? []).GroupBy(m => m.UserId).Select(g => g.First()).ToList();
            if (members.Any(m => m.Role is not ("chair" or "member" or "hr"))) throw Bad("دور العضو غير صحيح.");
            var hrIds = (await db.QueryAsync<int>("SELECT DISTINCT UserId FROM dbo.UserRoles WHERE RoleCode IN ('specialist', 'hr_exec')", transaction: tx)).ToHashSet();
            if (!members.Any(m => m.Role == "hr" && hrIds.Contains(m.UserId))) throw Bad("يضم فريق المعايرة ممثلاً من الموارد البشرية (دور hr لمستخدم من الموارد البشرية).");
            var before = await Team(db, uid, tx);
            await db.ExecuteAsync("DELETE FROM dbo.CalUnitTeam WHERE UnitId = @uid", new { uid }, tx);
            foreach (var m in members)
                await db.ExecuteAsync("INSERT INTO dbo.CalUnitTeam (UnitId, UserId, [Role]) VALUES (@uid, @id, @role)", new { uid, id = m.UserId, role = m.Role }, tx);
            await Audit(db, tx, me, "تشكيل فريق المعايرة", "calunit", uid, u.Name, before.Select(t => new { t.UserId, t.Role }), members);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // US-24: توزيع مقاعد الوحدة على الإدارات بمبررات
        api.MapPut("/calibration/units/{uid:int}/dept-seats", async (HttpContext ctx, int uid, DeptSeatsReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "deputy", "ceo");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var u = await LoadUnit(db, uid, tx);
            if (u.State == "closed") throw Bad("أُغلقت معايرة الوحدة.");
            var seats = SeatsFor((await Members(db, u.CycleId, tx)).Where(m => m.UnitId == uid).ToList(), await LoadModel(db, u.CycleId, tx), u.Extra4, u.Extra5);
            var rows = req.Rows ?? [];
            if (rows.Any(r => r.Seats4 < 0 || r.Seats5 < 0 || string.IsNullOrWhiteSpace(r.Justification))) throw Bad("لكل إدارة مقاعدها ومبررها.");
            if (rows.Sum(r => r.Seats4) > seats.Seats4 || rows.Sum(r => r.Seats5) > seats.Seats5) throw Bad($"المجموع يتجاوز مقاعد الوحدة: (4) {seats.Seats4} و(5) {seats.Seats5}.");
            await db.ExecuteAsync("DELETE FROM dbo.CalUnitDeptSeats WHERE UnitId = @uid", new { uid }, tx);
            foreach (var r in rows)
                await db.ExecuteAsync("INSERT INTO dbo.CalUnitDeptSeats (UnitId, ExecDeptId, Seats4, Seats5, Justification) VALUES (@uid, @e, @s4, @s5, @j)",
                    new { uid, e = r.ExecDeptId, s4 = r.Seats4, s5 = r.Seats5, j = r.Justification!.Trim() }, tx);
            await Audit(db, tx, me, "توزيع مقاعد الوحدة على الإدارات (US-24)", "calunit", uid, u.Name, after: rows);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // US-26: الرئيس التنفيذي يعيد توزيع المقاعد الشاغرة بين الوحدات
        api.MapPut("/calibration/{cycleId:int}/pool", async (HttpContext ctx, int cycleId, PoolReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "ceo");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            if (await ReleaseApproved(db, cycleId, tx)) throw Bad("اعتُمدت النتائج (BR-REL-03).");
            var model = await LoadModel(db, cycleId, tx);
            var members = await Members(db, cycleId, tx);
            var units = (await db.QueryAsync<UnitRow>("SELECT Id, CycleId, Name, [State], Extra4, Extra5 FROM dbo.CalUnits WHERE CycleId = @cycleId", new { cycleId }, tx)).ToList();
            var rows = (req.Units ?? []).ToDictionary(x => x.UnitId);
            if (rows.Keys.Any(k => units.All(u => u.Id != k)) || rows.Values.Any(x => x.Extra4 < 0 || x.Extra5 < 0)) throw Bad("وحدة غير معروفة أو عدد سالب.");
            var pool = Pool(units.Select(u => (SeatsFor(members.Where(m => m.UnitId == u.Id).ToList(), model, 0, 0), 0, 0)));
            var e4 = units.Sum(u => rows.TryGetValue(u.Id, out var x) ? x.Extra4 : u.Extra4);
            var e5 = units.Sum(u => rows.TryGetValue(u.Id, out var x) ? x.Extra5 : u.Extra5);
            if (e4 > pool.Pool4 || e5 > pool.Pool5) throw Bad($"المقاعد الشاغرة المتاحة: (4) {pool.Pool4} و(5) {pool.Pool5} (BR-CAB-04).");
            foreach (var x in rows.Values) await db.ExecuteAsync("UPDATE dbo.CalUnits SET Extra4 = @a, Extra5 = @b WHERE Id = @id", new { a = x.Extra4, b = x.Extra5, id = x.UnitId }, tx);
            await Audit(db, tx, me, "إعادة توزيع المقاعد الشاغرة (US-26)", "cycle", cycleId, after: rows.Values);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // بدء معايرة الوحدة (AC-15: لا تبدأ وحدة أقل من 10)
        api.MapPost("/calibration/units/{uid:int}/start", async (HttpContext ctx, int uid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Leaders);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var u = await LoadUnit(db, uid, tx);
            if (u.State != "draft") throw Bad("بدأت معايرة الوحدة من قبل.");
            var model = await LoadModel(db, u.CycleId, tx);
            if (model.State != "approved") throw Bad("لم يُعتمد نموذج التصنيف الإجباري بعد (US-22).");
            var ms = (await Members(db, u.CycleId, tx)).Where(m => m.UnitId == uid).ToList();
            var n = ms.Count(m => m.Counted);
            if (n < MinUnitSize) throw Bad($"الوحدة فيها {n} مشمولين بالتصنيف، أقل من {MinUnitSize}؛ ادمجها مع وحدة مماثلة قبل المتابعة (BR-CAB-03).");
            var pending = ms.Count(m => m.YearendState != "approved");
            if (pending > 0) throw Bad($"{pending} من تقييمات الوحدة الأولية لم تُعتمد بعد.");
            var team = await Team(db, uid, tx);
            if (!team.Any(t => t.Role == "hr" && t.IsHr)) throw Bad("شكّل فريق المعايرة أولاً، ويضم ممثلاً من الموارد البشرية.");
            await db.ExecuteAsync("UPDATE dbo.CalUnits SET [State] = 'in_session', StartedAt = @now WHERE Id = @uid", new { uid, now = AppClock.UtcNow }, tx);
            await Audit(db, tx, me, "بدء معايرة وحدة", "calunit", uid, u.Name);
            var cycle = await db.ExecuteScalarAsync<string>("SELECT Name FROM dbo.Cycles WHERE Id = @c", new { c = u.CycleId }, tx);
            foreach (var t in team.Where(t => t.EmployeeId is not null))
                await Notify.Send(db, tx, "NT-09", t.EmployeeId!.Value, null, new() { ["unit"] = u.Name, ["cycle"] = cycle ?? "" }, $"nt09-{uid}-{t.UserId}");
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // US-25: الوحدة ومرشحوها مع النتائج والمبررات
        api.MapGet("/calibration/units/{uid:int}", async (HttpContext ctx, int uid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var u = await LoadUnit(db, uid, null);
            var team = await Team(db, uid, null);
            var member = team.Any(t => t.UserId == me.UserId);
            if (!member && !me.Has([.. Hr, "deputy", "ceo"])) throw Forbidden();
            var model = await LoadModel(db, u.CycleId, null);
            var ms = (await Members(db, u.CycleId, null)).Where(m => m.UnitId == uid).Where(m => m.EmployeeId != me.EmployeeId).OrderByDescending(m => m.Score ?? -1).ToList();
            var seats = SeatsFor((await Members(db, u.CycleId, null)).Where(m => m.UnitId == uid).ToList(), model, u.Extra4, u.Extra5);
            var just = (await db.QueryAsync<(int RecordId, string ItemType, int? Rating, string Justification)>(@"SELECT v.CycleEmployeeId, i.ItemType, i.Rating, i.Justification FROM dbo.YearendItems i
 JOIN dbo.YearendReviews v ON v.Id = i.ReviewId WHERE i.Justification <> N'' AND v.CycleEmployeeId IN @ids", new { ids = ms.Select(m => m.Id).DefaultIfEmpty(0) })).ToLookup(x => x.RecordId);
            var deptSeats = await db.QueryAsync("SELECT ExecDeptId, Seats4, Seats5, Justification FROM dbo.CalUnitDeptSeats WHERE UnitId = @uid", new { uid });
            var released = await ReleaseApproved(db, u.CycleId, null);
            return Results.Ok(new
            {
                unit = new { u.Id, u.CycleId, u.Name, u.State, u.Extra4, u.Extra5, u.StartedAt, u.ClosedAt, minutes = u.Minutes is null ? null : JsonSerializer.Deserialize<object>(u.Minutes) },
                model, seats, team = team.Select(t => new { t.UserId, t.Role, t.Name, t.IsHr }), deptSeats,
                members = ms.Select(m => new
                {
                    m.Id, m.EmployeeNo, m.FullName, m.JobTitle, m.ExecDeptId, m.ManagerName, m.Counted, m.SpecialCase, m.Score, m.CalcRating, m.Rating, m.CapReason,
                    m.CalibratedRating, m.CalibReason, m.CalibCriterion, effective = m.Effective, m.YearendState,
                    candidate = m.Rating is 4 or 5 or 1 or 2,
                    justifications = just[m.Id].Select(j => new { j.ItemType, j.Rating, j.Justification }),
                }),
                before = Distribution(ms.Where(m => m.Counted), m => m.Rating), after = Distribution(ms.Where(m => m.Counted), m => m.Effective),
                can = new
                {
                    rate = (member || me.Has("specialist")) && u.State == "in_session" && !released,
                    start = me.Has(Leaders) && u.State == "draft",
                    close = (member || me.Has("specialist")) && u.State == "in_session",
                    reopen = me.Has("specialist") && u.State == "closed" && !released,
                    team = me.Has(Leaders) && u.State != "closed",
                    deptSeats = me.Has("deputy", "ceo") && u.State != "closed",
                },
            });
        });

        // BR-CAB-06: التعديل على التقييم النهائي مباشرة بسبب ومعيار مفاضلة، ويبقى التقييم الأولي ونسبته
        api.MapPost("/calibration/units/{uid:int}/rate", async (HttpContext ctx, int uid, CalibrateReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var u = await LoadUnit(db, uid, tx);
            var team = await Team(db, uid, tx);
            if (!team.Any(t => t.UserId == me.UserId) && !me.Has("specialist")) throw Forbidden("يعدّل فريق معايرة الوحدة.");
            if (u.State != "in_session") throw Bad("الوحدة ليست قيد المعايرة.");
            if (await ReleaseApproved(db, u.CycleId, tx)) throw Bad("اعتُمدت النتائج وأُقفلت (BR-REL-03).");
            var m = (await Members(db, u.CycleId, tx)).FirstOrDefault(x => x.Id == req.RecordId && x.UnitId == uid) ?? throw NotFound("الموظف ليس في هذه الوحدة.");
            if (m.EmployeeId == me.EmployeeId) throw Forbidden("لا يعدّل أحد تقييمه.");
            if (req.Rating is < 1 or > 5) throw Bad("التقييم من 1 إلى 5.");
            var reason = (req.Reason ?? "").Trim();
            var criterion = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ListItems WHERE ListCode = 'tiebreak' AND Code = @c", new { c = req.Criterion }, tx) > 0 ? req.Criterion : null;
            if (reason == "" || criterion is null) throw Bad("السبب ومعيار المفاضلة إلزاميان (BR-CAB-06).");
            var r = await Planning.LoadRecord(db, m.Id, tx);
            var (cap, why) = Yearend.CapFor(r);
            if (cap is int c && req.Rating > c) throw Bad($"القيد مفروض في المعايرة: {why} (BR-CAL-11).");
            var clear = req.Rating == m.Rating;
            await db.ExecuteAsync(@"UPDATE dbo.YearendReviews SET CalibratedRating = @rating, CalibReason = @reason, CalibCriterion = @criterion, CalibratedBy = @u, CalibratedAt = @now
 WHERE CycleEmployeeId = @id", new { rating = clear ? null : (int?)req.Rating, reason = clear ? "" : reason, criterion = clear ? null : criterion, u = me.UserId, now = AppClock.UtcNow, id = m.Id }, tx);
            await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, Note, At) VALUES (@id, 'calunit', 'calibrate', @from, @to, @u, @note, @now)",
                new { id = m.Id, from = (m.Effective ?? 0).ToString(), to = req.Rating.ToString(), u = me.UserId, note = $"{reason} — معيار: {criterion}", now = AppClock.UtcNow }, tx);
            await Audit(db, tx, me, "تعديل التقييم في المعايرة (BR-CAB-06)", "calunit", uid, m.FullName, new { rating = m.Effective }, new { rating = req.Rating, criterion }, reason);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // BR-CAB-05 وBR-CAB-07: الإغلاق بالتحقق من المقاعد وتوثيق المحضر
        api.MapPost("/calibration/units/{uid:int}/close", async (HttpContext ctx, int uid, CloseUnitReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var u = await LoadUnit(db, uid, tx);
            var team = await Team(db, uid, tx);
            if (!team.Any(t => t.UserId == me.UserId) && !me.Has("specialist")) throw Forbidden();
            if (u.State != "in_session") throw Bad("الوحدة ليست قيد المعايرة.");
            var model = await LoadModel(db, u.CycleId, tx);
            var ms = (await Members(db, u.CycleId, tx)).Where(m => m.UnitId == uid).ToList();
            var seats = SeatsFor(ms, model, u.Extra4, u.Extra5);
            var issues = new List<Issue>();
            if (seats.Used5 > seats.Seats5) issues.Add(new("BR-CAB-05", $"التقييم (5): {seats.Used5} من {seats.Seats5} مقاعد معتمدة.", true));
            if (seats.Used4 > seats.Seats4) issues.Add(new("BR-CAB-05", $"التقييم (4): {seats.Used4} من {seats.Seats4} مقاعد معتمدة.", true));
            var attendees = team.Where(t => (req.Attendees ?? []).Contains(t.UserId)).ToList();
            if (!attendees.Any(t => t.Role == "hr")) issues.Add(new("BR-CAB-07", "سجّل الحضور، ومنهم ممثل الموارد البشرية.", true));
            if (issues.Count > 0) throw new RuleException(issues);
            var criteria = (await db.QueryAsync<(string Code, string Name)>("SELECT Code, Name FROM dbo.ListItems WHERE ListCode = 'tiebreak'", transaction: tx)).ToDictionary(x => x.Code, x => x.Name);
            var minutes = new
            {
                unit = u.Name, closedAt = AppClock.UtcNow, closedBy = me.DisplayName,
                attendees = attendees.Select(a => new { a.Name, a.Role }),
                seats = new { seats.N, seats.Seats4, seats.Seats5, seats.Used4, seats.Used5, seats.Low, seats.LowLimit },
                before = Distribution(ms.Where(m => m.Counted), m => m.Rating), after = Distribution(ms.Where(m => m.Counted), m => m.Effective),
                changes = ms.Where(m => m.CalibratedRating is not null).Select(m => new
                {
                    m.EmployeeNo, m.FullName, preliminary = m.Rating, calibrated = m.CalibratedRating, reason = m.CalibReason, criterion = criteria.GetValueOrDefault(m.CalibCriterion ?? "", m.CalibCriterion ?? ""), counted = m.Counted,
                }),
                notes = (req.Notes ?? "").Trim(),
            };
            var json = JsonSerializer.Serialize(minutes, Json);
            await db.ExecuteAsync("UPDATE dbo.CalUnits SET [State] = 'closed', ClosedAt = @now, ClosedBy = @u, Minutes = @json WHERE Id = @uid", new { uid, now = AppClock.UtcNow, u = me.UserId, json }, tx);
            await Audit(db, tx, me, "إغلاق معايرة الوحدة وتوثيق المحضر (BR-CAB-07)", "calunit", uid, u.Name, after: json);
            await tx.CommitAsync();
            return Results.Ok(minutes);
        });

        api.MapPost("/calibration/units/{uid:int}/reopen", async (HttpContext ctx, int uid, ReasonReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            var reason = Clean(req.Reason);
            if (reason == "") throw Bad("اكتب السبب.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var u = await LoadUnit(db, uid, tx);
            if (u.State != "closed") throw Bad("الوحدة ليست مغلقة.");
            if (await ReleaseApproved(db, u.CycleId, tx)) throw Bad("اعتُمدت النتائج وأُقفلت (BR-REL-03).");
            if (await db.ExecuteScalarAsync<string?>("SELECT [State] FROM dbo.CycleRelease WHERE CycleId = @c", new { c = u.CycleId }, tx) == "recommended")
                await db.ExecuteAsync("UPDATE dbo.CycleRelease SET [State] = 'draft', RecommendedBy = NULL, RecommendedAt = NULL WHERE CycleId = @c", new { c = u.CycleId }, tx);
            await db.ExecuteAsync("UPDATE dbo.CalUnits SET [State] = 'in_session', ClosedAt = NULL, ClosedBy = NULL WHERE Id = @uid", new { uid }, tx);
            await Audit(db, tx, me, "إعادة فتح معايرة الوحدة", "calunit", uid, u.Name, reason: reason);
            await tx.CommitAsync();
            return Results.NoContent();
        });
    }

    private static async Task<int> CreateUnit(SqlConnection db, IDbTransaction tx, int cycleId, string name, IEnumerable<string> keys)
    {
        var id = await db.ExecuteScalarAsync<int>("INSERT INTO dbo.CalUnits (CycleId, Name, CreatedAt) OUTPUT INSERTED.Id VALUES (@cycleId, @name, @now)", new { cycleId, name, now = AppClock.UtcNow }, tx);
        foreach (var k in keys) await db.ExecuteAsync("INSERT INTO dbo.CalUnitScopes (UnitId, ScopeKey) VALUES (@id, @k)", new { id, k }, tx);
        return id;
    }
}
