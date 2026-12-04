using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>
/// مسار اعتماد إطلاق الدورة وفتح مراحلها (قرار 4 ديسمبر 2026): يرفع مختص إدارة الأداء أو مدير النظام الطلب بسببه،
/// ويعتمده المدير التنفيذي للموارد البشرية أو يرفضه بسبب. لا يعتمد مقدم الطلب طلبه، ويُنفَّذ الإجراء عند الاعتماد لا عند الرفع.
/// </summary>
public static class CycleApprovals
{
    private static readonly string[] Requesters = ["specialist", "admin"];
    private const string Approver = "hr_exec";

    public sealed class Row
    {
        public int Id { get; set; }
        public int CycleId { get; set; }
        public string Action { get; set; } = "";
        public string? PhaseCode { get; set; }
        public string? PhaseName { get; set; }
        public string State { get; set; } = "";
        public string Reason { get; set; } = "";
        public int RequestedBy { get; set; }
        public string RequestedByName { get; set; } = "";
        public DateTime RequestedAt { get; set; }
        public string? DecidedByName { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string DecisionNote { get; set; } = "";
    }

    private const string Select = @"SELECT q.Id, q.CycleId, q.[Action], q.PhaseCode, p.Name AS PhaseName, q.[State], q.Reason, q.RequestedBy, ru.DisplayName AS RequestedByName, q.RequestedAt,
 du.DisplayName AS DecidedByName, q.DecidedAt, q.DecisionNote FROM dbo.CycleActionRequests q JOIN dbo.Users ru ON ru.Id = q.RequestedBy LEFT JOIN dbo.Users du ON du.Id = q.DecidedBy
 LEFT JOIN dbo.CyclePhases p ON p.CycleId = q.CycleId AND p.Code = q.PhaseCode";

    private static string Label(string action, string? phase, string cycle) => action == "launch" ? $"إطلاق {cycle} وفتح التخطيط" : $"فتح مرحلة {phase} في {cycle}";

    /// <summary>السبب اختياري في جسم الطلب.</summary>
    public static async Task<string?> Reason(HttpContext ctx)
    {
        if (!ctx.Request.HasJsonContentType()) return null;
        try { return (await ctx.Request.ReadFromJsonAsync<ReasonReq>())?.Reason; } catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>رفع طلب إطلاق أو فتح مرحلة. يُتحقق من الموانع عند الرفع وعند الاعتماد.</summary>
    public static async Task<IResult> Request(HttpContext ctx, int id, string action, string? code, string? reasonText)
    {
        await using var db = await Open();
        var me = await Me(ctx, db, Requesters);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var cycle = await db.QuerySingleOrDefaultAsync<(string Name, string Status)>("SELECT Name, [Status] FROM dbo.Cycles WHERE Id = @id", new { id }, tx);
        if (cycle.Name is null) throw NotFound("الدورة غير موجودة.");
        string? phaseName = null;
        if (action == "launch")
        {
            var problems = await Cycles.LaunchProblems(db, tx, id);
            if (problems.Count > 0) throw Cycles.LaunchBlocked(problems);
        }
        else
        {
            if (cycle.Status != "open") throw Bad("الدورة غير مطلقة.");
            var ph = await db.QuerySingleOrDefaultAsync<(string Name, bool IsOpen)>("SELECT Name, IsOpen FROM dbo.CyclePhases WHERE CycleId = @id AND Code = @code", new { id, code }, tx);
            if (ph.Name is null) throw NotFound("المرحلة غير موجودة.");
            if (ph.IsOpen) throw Bad("المرحلة مفتوحة.");
            phaseName = ph.Name;
        }
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.CycleActionRequests WHERE CycleId = @id AND [Action] = @action AND ISNULL(PhaseCode, '') = ISNULL(@code, '') AND [State] = 'pending'",
                new { id, action, code }, tx) > 0)
            throw Bad("يوجد طلب قائم للإجراء نفسه بانتظار الاعتماد.");
        var reason = Clean(reasonText);
        var rid = await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.CycleActionRequests (CycleId, [Action], PhaseCode, [State], Reason, RequestedBy, RequestedAt)
 OUTPUT INSERTED.Id VALUES (@id, @action, @code, 'pending', @reason, @u, @now)", new { id, action, code, reason, u = me.UserId, now = AppClock.UtcNow }, tx);
        var label = Label(action, phaseName, cycle.Name);
        await Audit(db, tx, me, "رفع طلب " + label, "cycle", id, cycle.Name, reason: reason);
        foreach (var e in await db.QueryAsync<int>(@"SELECT DISTINCT u.EmployeeId FROM dbo.Users u JOIN dbo.UserRoles ur ON ur.UserId = u.Id
 WHERE ur.RoleCode = @Approver AND u.IsActive = 1 AND u.EmployeeId IS NOT NULL AND u.Id <> @me", new { Approver, me = me.UserId }, tx))
            await Notify.Send(db, tx, "NT-CYR", e, null, new() { ["action"] = label, ["author"] = me.DisplayName, ["note"] = reason == "" ? "" : "السبب: " + reason }, $"cyr-{rid}-{e}");
        await tx.CommitAsync();
        return Results.Accepted(value: new { requestId = rid, state = "pending" });
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/cycles/{id:int}/requests", async (HttpContext ctx, int id) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist", "admin", Approver, "ceo");
            var rows = await db.QueryAsync<Row>(Select + " WHERE q.CycleId = @id ORDER BY CASE WHEN q.[State] = 'pending' THEN 0 ELSE 1 END, q.RequestedAt DESC", new { id });
            return Results.Ok(rows.Select(r => new
            {
                r.Id, r.Action, r.PhaseCode, r.PhaseName, r.State, r.Reason, r.RequestedByName, r.RequestedAt, r.DecidedByName, r.DecidedAt, r.DecisionNote,
                can = new
                {
                    decide = r.State == "pending" && me.Has(Approver) && r.RequestedBy != me.UserId,
                    cancel = r.State == "pending" && r.RequestedBy == me.UserId,
                },
            }));
        });

        // الطلبات القائمة في كل الدورات، لصفحة المعتمد الرئيسية
        api.MapGet("/cycles/requests/pending", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            if (!me.Has(Approver)) return Results.Ok(Array.Empty<object>());
            var rows = await db.QueryAsync<Row>(Select + " WHERE q.[State] = 'pending' ORDER BY q.RequestedAt");
            var names = (await db.QueryAsync<(int Id, string Name)>("SELECT Id, Name FROM dbo.Cycles")).ToDictionary(x => x.Id, x => x.Name);
            return Results.Ok(rows.Select(r => new { r.Id, r.CycleId, cycleName = names.GetValueOrDefault(r.CycleId, ""), title = Label(r.Action, r.PhaseName, names.GetValueOrDefault(r.CycleId, "")),
                r.Reason, r.RequestedByName, r.RequestedAt, canDecide = r.RequestedBy != me.UserId }));
        });

        api.MapPost("/cycles/requests/{rid:int}/decide", async (HttpContext ctx, int rid, DecisionReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Approver);
            var approve = req.Decision switch { "approve" => true, "reject" => false, _ => throw Bad("اختر القرار.") };
            var note = (req.Note ?? "").Trim();
            if (!approve && note == "") throw Bad("اكتب سبب الرفض (BR-WF-01).");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var q = await db.QuerySingleOrDefaultAsync<Row>(Select + " WHERE q.Id = @rid", new { rid }, tx) ?? throw NotFound("الطلب غير موجود.");
            if (q.State != "pending") throw Bad("الطلب ليس بانتظار الاعتماد.");
            if (q.RequestedBy == me.UserId) throw Forbidden("لا يعتمد مقدم الطلب طلبه.");
            var cycleName = await db.ExecuteScalarAsync<string>("SELECT Name FROM dbo.Cycles WHERE Id = @id", new { id = q.CycleId }, tx) ?? "";
            if (approve)
            {
                if (q.Action == "launch") await Cycles.Launch(db, tx, me, q.CycleId);
                else await Cycles.OpenPhase(db, tx, me, q.CycleId, q.PhaseCode!);
            }
            await db.ExecuteAsync("UPDATE dbo.CycleActionRequests SET [State] = @st, DecidedBy = @u, DecidedAt = @now, DecisionNote = @note WHERE Id = @rid",
                new { rid, st = approve ? "approved" : "rejected", u = me.UserId, now = AppClock.UtcNow, note }, tx);
            var label = Label(q.Action, q.PhaseName, cycleName);
            await Audit(db, tx, me, (approve ? "اعتماد طلب " : "رفض طلب ") + label, "cycle", q.CycleId, cycleName, reason: note);
            var requester = await db.ExecuteScalarAsync<int?>("SELECT EmployeeId FROM dbo.Users WHERE Id = @u", new { u = q.RequestedBy }, tx);
            if (requester is int e)
                await Notify.Send(db, tx, "NT-CYD", e, null, new() { ["decision"] = approve ? "اعتُمد" : "رُفض", ["action"] = label, ["note"] = note == "" ? "" : "الملاحظة: " + note });
            await tx.CommitAsync();
            return Results.Ok(new { state = approve ? "approved" : "rejected" });
        });

        api.MapPost("/cycles/requests/{rid:int}/cancel", async (HttpContext ctx, int rid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Requesters);
            var n = await db.ExecuteAsync("UPDATE dbo.CycleActionRequests SET [State] = 'cancelled', DecidedAt = @now WHERE Id = @rid AND [State] = 'pending' AND RequestedBy = @u",
                new { rid, u = me.UserId, now = AppClock.UtcNow });
            if (n == 0) throw Bad("لا يُسحب إلا طلبك القائم.");
            return Results.NoContent();
        });
    }
}
