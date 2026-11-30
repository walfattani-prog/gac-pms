using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

public record RewardReq(int Rating, decimal BonusPct, decimal RaisePct);
public record RewardsReq(List<RewardReq>? Rewards);
public record PublishDateReq(DateTime? Date);
public record MeetingReq(DateTime? MeetingDate, string? DiffReason, string? DevSummary);
public record PriorRowReq(string? EmployeeNo, int Year, int Rating);
public record PriorReq(List<PriorRowReq>? Rows, string? Source);
public record EscActionReq(string? Action, string? Note);

/// <summary>
/// اعتماد النتائج وإبلاغها (PR-08): توصية النائب ثم اعتماد الرئيس التنفيذي للنتائج ومقدار المكافأة والعلاوة لكل فئة (US-27)،
/// فتُقفل النتائج (BR-REL-03) ويُفتح ملف متابعة لكل نتيجة 1 أو 2 ويُصعَّد إن تكررت دورتين (BR-LOW-01، BR-LOW-02)؛
/// ثم النشر للمدراء أولاً ثم للموظفين في تاريخ محدد يبدأ منه عدّ مهلة التظلم (US-28، BR-REL-01)، واجتماع النتيجة (US-29)،
/// واطلاع الموظف (US-30)، وملفا الرواتب والتدريب (BR-REL-04، BR-SC-01).
/// </summary>
public static class Release
{
    private static readonly string[] Hr = ["specialist", "hr_exec", "admin"];

    public sealed class ReleaseRow
    {
        public int CycleId { get; set; }
        public string State { get; set; } = "draft";
        public DateTime? RecommendedAt { get; set; }
        public string RecommendNote { get; set; } = "";
        public DateTime? ApprovedAt { get; set; }
        public DateTime? PublishedManagersAt { get; set; }
        public DateTime? EmployeesPublishOn { get; set; }
        public DateTime? PublishedEmployeesAt { get; set; }
    }

    public static async Task<ReleaseRow> Load(SqlConnection db, int cycleId, IDbTransaction? tx) =>
        await db.QuerySingleOrDefaultAsync<ReleaseRow>("SELECT * FROM dbo.CycleRelease WHERE CycleId = @cycleId", new { cycleId }, tx) ?? new ReleaseRow { CycleId = cycleId };

    private static async Task Ensure(SqlConnection db, IDbTransaction tx, int cycleId) =>
        await db.ExecuteAsync("IF NOT EXISTS (SELECT 1 FROM dbo.CycleRelease WHERE CycleId = @cycleId) INSERT INTO dbo.CycleRelease (CycleId, [State]) VALUES (@cycleId, 'draft')", new { cycleId }, tx);

    /// <summary>أعضاء الوحدات (وهم الذين تُعتمد نتائجهم الرسمية)، مع حالة وحداتهم.</summary>
    private static async Task<(List<Calibration.Member> Members, int Units, int Closed)> UnitScope(SqlConnection db, int cycleId, IDbTransaction? tx)
    {
        var members = (await Calibration.Members(db, cycleId, tx)).Where(m => m.UnitId is not null).ToList();
        var units = (await db.QueryAsync<string>("SELECT [State] FROM dbo.CalUnits WHERE CycleId = @cycleId", new { cycleId }, tx)).ToList();
        return (members, units.Count, units.Count(s => s == "closed"));
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/release/{cycleId:int}", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, [.. Hr, "deputy", "ceo"]);
            var rel = await Load(db, cycleId, null);
            var (members, units, closed) = await UnitScope(db, cycleId, null);
            var rewards = await db.QueryAsync("SELECT Rating, BonusPct, RaisePct FROM dbo.ReleaseRewards WHERE CycleId = @cycleId ORDER BY Rating", new { cycleId });
            var stats = await db.QuerySingleAsync(@"SELECT COUNT(v.FinalRating) AS Finals, COUNT(v.NotifiedAt) AS Notified, COUNT(v.MeetingAt) AS Meetings, COUNT(v.ResultAckAt) AS Acks
 FROM dbo.YearendReviews v JOIN dbo.CycleEmployees r ON r.Id = v.CycleEmployeeId WHERE r.CycleId = @cycleId", new { cycleId });
            var unassigned = (await Calibration.Members(db, cycleId, null)).Count(m => m.UnitId is null);
            return Results.Ok(new
            {
                release = rel, rewards, units, closedUnits = closed, members = members.Count, unassigned, stats,
                distribution = Enumerable.Range(1, 5).Select(l => new { rating = l, count = members.Count(m => (m.FinalRating ?? m.Effective) == l) }),
                can = new
                {
                    rewards = me.Has("specialist") && rel.State == "draft",
                    recommend = me.Has("deputy") && rel.State == "draft" && units > 0 && closed == units,
                    approve = me.Has("ceo") && rel.State == "recommended",
                    publishManagers = me.Has("specialist") && rel.State == "approved" && rel.PublishedManagersAt is null,
                    publishEmployees = me.Has("specialist") && rel.PublishedManagersAt is not null && rel.PublishedEmployeesAt is null,
                    export = me.Has(Hr) && rel.State == "approved",
                },
            });
        });

        api.MapPut("/release/{cycleId:int}/rewards", async (HttpContext ctx, int cycleId, RewardsReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            await Ensure(db, tx, cycleId);
            if ((await Load(db, cycleId, tx)).State != "draft") throw Bad("رُفعت النتائج للاعتماد؛ لا تتغير نسب المكافأة والعلاوة.");
            var rows = (req.Rewards ?? []).Where(r => r.Rating is >= 1 and <= 5).GroupBy(r => r.Rating).Select(g => g.First()).ToList();
            if (rows.Any(r => r.BonusPct < 0 || r.RaisePct < 0)) throw Bad("النسب لا تكون سالبة.");
            await db.ExecuteAsync("DELETE FROM dbo.ReleaseRewards WHERE CycleId = @cycleId", new { cycleId }, tx);
            foreach (var r in rows) await db.ExecuteAsync("INSERT INTO dbo.ReleaseRewards (CycleId, Rating, BonusPct, RaisePct) VALUES (@cycleId, @Rating, @BonusPct, @RaisePct)",
                new { cycleId, r.Rating, r.BonusPct, r.RaisePct }, tx);
            await Audit(db, tx, me, "إعداد نسب المكافأة والعلاوة لكل فئة تقييم", "cycle", cycleId, after: rows);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // توصية النائب: بعد إغلاق معايرة كل الوحدات
        api.MapPost("/release/{cycleId:int}/recommend", async (HttpContext ctx, int cycleId, ReasonReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "deputy");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            await Ensure(db, tx, cycleId);
            var rel = await Load(db, cycleId, tx);
            if (rel.State != "draft") throw Bad("أُوصي بالنتائج من قبل.");
            var (_, units, closed) = await UnitScope(db, cycleId, tx);
            if (units == 0 || closed < units) throw Bad($"أُغلقت معايرة {closed} من {units} وحدات؛ تُرفع التوصية بعد إغلاقها كلها.");
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ReleaseRewards WHERE CycleId = @cycleId", new { cycleId }, tx) < 5)
                throw Bad("حدّد نسب المكافأة والعلاوة للفئات الخمس أولاً.");
            await db.ExecuteAsync("UPDATE dbo.CycleRelease SET [State] = 'recommended', RecommendedBy = @u, RecommendedAt = @now, RecommendNote = @note WHERE CycleId = @cycleId",
                new { u = me.UserId, now = AppClock.UtcNow, note = Clean(req.Reason), cycleId }, tx);
            await Audit(db, tx, me, "التوصية بالنتائج النهائية ومقدار المكافأة والعلاوة", "cycle", cycleId, reason: Clean(req.Reason));
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // US-27: اعتماد الرئيس التنفيذي، فتُقفل النتائج وتُطبَّق قواعد الأداء المنخفض
        api.MapPost("/release/{cycleId:int}/approve", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "ceo");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var rel = await Load(db, cycleId, tx);
            if (rel.State != "recommended") throw Bad("لم يُوصَ بالنتائج بعد.");
            var (members, units, closed) = await UnitScope(db, cycleId, tx);
            if (closed < units) throw Bad("أُعيد فتح معايرة إحدى الوحدات.");
            var now = AppClock.UtcNow;
            var year = await db.ExecuteScalarAsync<int>("SELECT [Year] FROM dbo.Cycles WHERE Id = @cycleId", new { cycleId }, tx);
            var opened = 0; var escalated = 0;
            foreach (var m in members.Where(m => m.Effective is not null))
            {
                var final = m.Effective!.Value;
                await db.ExecuteAsync("UPDATE dbo.YearendReviews SET FinalRating = @final, FinalApprovedAt = @now WHERE CycleEmployeeId = @id", new { final, now, id = m.Id }, tx);
                if (final > 2) continue;
                var r = await Planning.LoadRecord(db, m.Id, tx);
                await LowPerf.OpenIfNone(db, tx, r, "final", final); // BR-LOW-01
                opened++;
                // BR-LOW-02: نتيجة نهائية 1 أو 2 في الدورة السابقة (من النظام أو مستوردة)
                var prior = await db.ExecuteScalarAsync<int?>(@"SELECT TOP 1 x.Rating FROM (
 SELECT v.FinalRating AS Rating, 0 AS Src FROM dbo.YearendReviews v JOIN dbo.CycleEmployees cr ON cr.Id = v.CycleEmployeeId JOIN dbo.Cycles c ON c.Id = cr.CycleId
  WHERE cr.EmployeeId = @emp AND c.[Year] = @y AND v.FinalRating IS NOT NULL
 UNION ALL SELECT FinalRating, 1 FROM dbo.PriorResults WHERE EmployeeId = @emp AND [Year] = @y) x ORDER BY x.Src", new { emp = m.EmployeeId, y = year - 1 }, tx);
                if (prior is not (1 or 2)) continue;
                var fid = await db.ExecuteScalarAsync<int>("SELECT TOP 1 Id FROM dbo.LowPerfFiles WHERE CycleEmployeeId = @id AND [State] <> 'closed' ORDER BY Id DESC", new { id = m.Id }, tx);
                await db.ExecuteAsync("UPDATE dbo.LowPerfFiles SET Escalated = 1, EscalatedAt = @now, PriorRating = @prior WHERE Id = @fid", new { now, prior, fid }, tx);
                await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, Note, At) VALUES (@id, 'lowperf', 'escalate', 'open', 'escalated', NULL, @note, @now)",
                    new { id = m.Id, note = $"ملف #{fid}: تقييم نهائي {final} بعد {prior} في {year - 1} (BR-LOW-02)", now }, tx);
                var vars = new Dictionary<string, string> { ["rating"] = final.ToString() };
                var nl = r.ManagerId is int mg ? await db.ExecuteScalarAsync<int?>("SELECT ManagerId FROM dbo.Employees WHERE Id = @mg", new { mg }, tx) : null;
                if (nl is int n) await Notify.Planning(db, tx, "NT-LPE", r, n, vars);
                await LowPerf.ToSpecialists(db, tx, "NT-LPE", r, vars);
                escalated++;
            }
            // SC-09: التقييم المعادل للمعارين يُعتمد مع النتائج
            await db.ExecuteAsync(@"UPDATE v SET FinalApprovedAt = @now FROM dbo.YearendReviews v JOIN dbo.CycleEmployees r ON r.Id = v.CycleEmployeeId
 WHERE r.CycleId = @cycleId AND r.SpecialCase = 'SC-09' AND v.FinalRating IS NOT NULL AND v.FinalApprovedAt IS NULL", new { now, cycleId }, tx);
            await db.ExecuteAsync("UPDATE dbo.CycleRelease SET [State] = 'approved', ApprovedBy = @u, ApprovedAt = @now WHERE CycleId = @cycleId", new { u = me.UserId, now, cycleId }, tx);
            await Audit(db, tx, me, "اعتماد النتائج النهائية وإقفالها (US-27، BR-REL-03)", "cycle", cycleId, after: new { members = members.Count, lowPerformanceFiles = opened, escalated });
            await tx.CommitAsync();
            return Results.Ok(new { finals = members.Count, lowPerformanceFiles = opened, escalated });
        });

        // US-28: النشر للمدراء أولاً
        api.MapPost("/release/{cycleId:int}/publish-managers", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var rel = await Load(db, cycleId, tx);
            if (rel.State != "approved") throw Bad("لم تُعتمد النتائج بعد.");
            if (rel.PublishedManagersAt is not null) throw Bad("نُشرت للمدراء من قبل.");
            await db.ExecuteAsync("UPDATE dbo.CycleRelease SET PublishedManagersAt = @now WHERE CycleId = @cycleId", new { now = AppClock.UtcNow, cycleId }, tx);
            var cycle = await db.ExecuteScalarAsync<string>("SELECT Name FROM dbo.Cycles WHERE Id = @cycleId", new { cycleId }, tx) ?? "";
            var managers = await db.QueryAsync<int>(@"SELECT DISTINCT r.ManagerId FROM dbo.CycleEmployees r JOIN dbo.YearendReviews v ON v.CycleEmployeeId = r.Id
 WHERE r.CycleId = @cycleId AND v.FinalRating IS NOT NULL AND r.ManagerId IS NOT NULL", new { cycleId }, tx);
            foreach (var m in managers) await Notify.Send(db, tx, "NT-RELM", m, null, new() { ["cycle"] = cycle }, $"relm-{cycleId}-{m}");
            await Audit(db, tx, me, "نشر النتائج للمدراء (US-28)", "cycle", cycleId);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // تاريخ النشر للموظفين؛ ينشر النظام فيه آلياً، أو فوراً إن كان اليوم
        api.MapPut("/release/{cycleId:int}/employees-date", async (HttpContext ctx, int cycleId, PublishDateReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var rel = await Load(db, cycleId, tx);
            if (rel.PublishedManagersAt is null) throw Bad("انشر النتائج للمدراء أولاً.");
            if (rel.PublishedEmployeesAt is not null) throw Bad("نُشرت النتائج للموظفين.");
            var date = (req.Date ?? AppClock.Today.ToDateTime(TimeOnly.MinValue)).Date;
            if (date < AppClock.Today.ToDateTime(TimeOnly.MinValue)) throw Bad("التاريخ في الماضي.");
            await db.ExecuteAsync("UPDATE dbo.CycleRelease SET EmployeesPublishOn = @date WHERE CycleId = @cycleId", new { date, cycleId }, tx);
            await Audit(db, tx, me, "تحديد تاريخ نشر النتائج للموظفين", "cycle", cycleId, after: date.ToString("yyyy-MM-dd"));
            var published = 0;
            if (date <= AppClock.Today.ToDateTime(TimeOnly.MinValue)) published = await PublishEmployees(db, tx, cycleId);
            await tx.CommitAsync();
            return Results.Ok(new { date, published });
        });

        // US-29: اجتماع النتيجة، وسبب أي فرق عن التقييم الأولي
        api.MapPut("/planning/records/{id:int}/result-meeting", async (HttpContext ctx, int id, MeetingReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var r = await Planning.LoadRecord(db, id, tx);
            var roles = await Planning.RolesFor(db, me, r, tx);
            if (!roles.Manager) throw Forbidden("يوثّق اجتماع النتيجة المدير المباشر.");
            if ((await Load(db, r.CycleId, tx)).PublishedManagersAt is null) throw Bad("لم تُنشر النتائج للمدراء بعد.");
            var v = await db.QuerySingleOrDefaultAsync<(int? FinalRating, int? Rating)>("SELECT FinalRating, Rating FROM dbo.YearendReviews WHERE CycleEmployeeId = @id", new { id }, tx);
            if (v.FinalRating is null) throw Bad("لا توجد نتيجة نهائية لهذا الموظف.");
            if (req.MeetingDate is not DateTime md || md.Date > AppClock.Today.ToDateTime(TimeOnly.MinValue)) throw Bad("حدّد تاريخ الاجتماع (لا يكون في المستقبل).");
            var diff = (req.DiffReason ?? "").Trim();
            var dev = (req.DevSummary ?? "").Trim();
            if (v.FinalRating != v.Rating && diff == "") throw Bad($"النتيجة النهائية {v.FinalRating} تختلف عن التقييم الأولي {v.Rating}؛ اكتب سبب الفرق كما نوقش مع الموظف (US-29).");
            if (dev == "") throw Bad("اكتب ملخص مناقشة خطة التطوير.");
            await db.ExecuteAsync(@"UPDATE dbo.YearendReviews SET MeetingDate = @md, MeetingDiffReason = @diff, MeetingDevSummary = @dev, MeetingBy = @u, MeetingAt = @now WHERE CycleEmployeeId = @id",
                new { md = md.Date, diff, dev, u = me.UserId, now = AppClock.UtcNow, id }, tx);
            await Audit(db, tx, me, "توثيق اجتماع النتيجة", "yearend", id, await Planning.EmployeeName(db, r.EmployeeId, tx), after: new { meetingDate = md.Date, diff, dev });
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // US-30: اطلاع الموظف (لا يعني الموافقة)
        api.MapPost("/planning/records/{id:int}/result/acknowledge", async (HttpContext ctx, int id) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var r = await Planning.LoadRecord(db, id);
            if (me.EmployeeId != r.EmployeeId) throw Forbidden();
            if (await db.ExecuteAsync("UPDATE dbo.YearendReviews SET ResultAckAt = @now WHERE CycleEmployeeId = @id AND NotifiedAt IS NOT NULL AND ResultAckAt IS NULL", new { id, now = AppClock.UtcNow }) == 0)
                throw Bad("لا توجد نتيجة منشورة بانتظار اطلاعك.");
            await Audit(db, null, me, "اطلاع الموظف على النتيجة النهائية", "yearend", id, await Planning.EmployeeName(db, r.EmployeeId, null));
            return Results.NoContent();
        });

        // BR-REL-04 وBR-SC-01: ملف الرواتب: النتيجة ومؤشر الاستحقاق ونسبة التناسب ونسب المكافأة والعلاوة
        api.MapGet("/release/{cycleId:int}/payroll", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            await Me(ctx, db, Hr);
            if ((await Load(db, cycleId, null)).State != "approved") throw Bad("لم تُعتمد النتائج بعد.");
            var year = await db.ExecuteScalarAsync<int>("SELECT [Year] FROM dbo.Cycles WHERE Id = @cycleId", new { cycleId });
            var rows = await db.QueryAsync<PayRow>(@"
SELECT e.EmployeeNo, e.FullName, x.ShortName AS ExecName, v.FinalRating AS Final, v.Rating AS Prelim, r.RewardEligible AS Eligible, e.HireDate, w.BonusPct AS Bonus, w.RaisePct AS Raise, v.FinalApprovedAt AS Approved, v.NotifiedAt AS Notified
 FROM dbo.YearendReviews v JOIN dbo.CycleEmployees r ON r.Id = v.CycleEmployeeId JOIN dbo.Employees e ON e.Id = r.EmployeeId LEFT JOIN dbo.ExecDepts x ON x.Id = e.ExecDeptId
 LEFT JOIN dbo.ReleaseRewards w ON w.CycleId = r.CycleId AND w.Rating = v.FinalRating WHERE r.CycleId = @cycleId AND v.FinalRating IS NOT NULL ORDER BY e.EmployeeNo", new { cycleId });
            var start = new DateTime(year, 1, 1);
            var end = new DateTime(year, 12, 31);
            var labels = new Dictionary<string, string> { ["yes"] = "نعم", ["no"] = "لا", ["prorata"] = "نسبي", ["agreement"] = "حسب الاتفاق" };
            decimal Ratio(string eligible, DateTime? hire) => eligible switch
            {
                "no" => 0m,
                "prorata" => Math.Round((decimal)((end - (hire is DateTime h && h > start ? h : start)).TotalDays + 1) / (decimal)((end - start).TotalDays + 1), 4),
                _ => 1m,
            };
            var bytes = Xlsx.Write($"نتائج {year} للرواتب",
                ["الرقم الوظيفي", "الاسم", "الإدارة التنفيذية", "التقييم النهائي", "التقييم الأولي", "الاستحقاق", "نسبة التناسب", "نسبة المكافأة %", "نسبة العلاوة %", "تاريخ الاعتماد", "تاريخ الإبلاغ"],
                rows.Select(x => (IReadOnlyList<object?>)new object?[] { x.EmployeeNo, x.FullName, x.ExecName, x.Final, x.Prelim, labels.GetValueOrDefault(x.Eligible, x.Eligible),
                    Ratio(x.Eligible, x.HireDate), x.Bonus, x.Raise, x.Approved?.AddHours(3), x.Notified?.AddHours(3) }),
                [14, 28, 18, 12, 12, 12, 12, 14, 14, 14, 14]);
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"payroll-{year}.xlsx");
        });

        // الاحتياجات التدريبية من خطط التطوير ونتائج الجدارات (القسم 9.1)
        api.MapGet("/release/{cycleId:int}/training", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            await Me(ctx, db, Hr);
            var year = await db.ExecuteScalarAsync<int>("SELECT [Year] FROM dbo.Cycles WHERE Id = @cycleId", new { cycleId });
            var rows = await db.QueryAsync<TrainRow>(@"
SELECT e.EmployeeNo, e.FullName, c.Name AS Competency, el.Name AS Element, d.CurrentMastery AS Cur, d.TargetMastery AS Tgt, d.Priority, d.DevGoal, d.Methods, d.TargetQuarter AS Quarter, v.FinalRating AS Final
 FROM dbo.DevPlanItems d JOIN dbo.CycleEmployees r ON r.Id = d.CycleEmployeeId JOIN dbo.Employees e ON e.Id = r.EmployeeId
 LEFT JOIN dbo.Competencies c ON c.Id = d.CompetencyId LEFT JOIN dbo.CompetencyElements el ON el.Id = d.ElementId LEFT JOIN dbo.YearendReviews v ON v.CycleEmployeeId = r.Id
 WHERE r.CycleId = @cycleId AND r.[State] = 'approved' ORDER BY e.EmployeeNo, d.SortOrder", new { cycleId });
            var lists = (await db.QueryAsync<(string ListCode, string Code, string Name)>("SELECT ListCode, Code, Name FROM dbo.ListItems WHERE ListCode IN ('dev_method', 'dev_priority')")).ToDictionary(x => x.ListCode + ":" + x.Code, x => x.Name);
            string Methods(string m) => string.Join("، ", m.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => lists.GetValueOrDefault("dev_method:" + x, x)));
            var bytes = Xlsx.Write($"الاحتياجات التدريبية {year}",
                ["الرقم الوظيفي", "الاسم", "الجدارة", "العنصر", "الإتقان الحالي", "الإتقان المستهدف", "الأولوية", "الهدف التطويري", "طرق التطوير", "الربع المستهدف", "التقييم النهائي"],
                rows.Select(x => (IReadOnlyList<object?>)new object?[] { x.EmployeeNo, x.FullName, x.Competency, x.Element, x.Cur, x.Tgt, lists.GetValueOrDefault("dev_priority:" + x.Priority, x.Priority ?? ""),
                    x.DevGoal, Methods(x.Methods), x.Quarter, x.Final }),
                [14, 28, 22, 26, 12, 12, 12, 36, 30, 12, 12]);
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"training-{year}.xlsx");
        });

        // NFR-09 وAC-20: استيراد نتائج الدورات السابقة
        api.MapPost("/prior-results", async (HttpContext ctx, PriorReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var n = 0;
            foreach (var x in req.Rows ?? [])
            {
                var emp = await db.ExecuteScalarAsync<int?>("SELECT Id FROM dbo.Employees WHERE EmployeeNo = @no", new { no = (x.EmployeeNo ?? "").Trim() }, tx)
                    ?? throw Bad($"الرقم الوظيفي «{x.EmployeeNo}» غير موجود.");
                if (x.Rating is < 1 or > 5 || x.Year < 2000) throw Bad($"سطر «{x.EmployeeNo}»: السنة أو التقييم غير صحيح.");
                await db.ExecuteAsync(@"MERGE dbo.PriorResults AS t USING (SELECT @emp AS EmployeeId, @y AS [Year]) AS s ON t.EmployeeId = s.EmployeeId AND t.[Year] = s.[Year]
 WHEN MATCHED THEN UPDATE SET FinalRating = @r, Source = @src WHEN NOT MATCHED THEN INSERT (EmployeeId, [Year], FinalRating, Source) VALUES (@emp, @y, @r, @src);",
                    new { emp, y = x.Year, r = x.Rating, src = Clean(req.Source) == "" ? "استيراد" : Clean(req.Source) }, tx);
                n++;
            }
            await Audit(db, tx, me, "استيراد نتائج الدورات السابقة", "prior", 0, after: req.Rows);
            await tx.CommitAsync();
            return Results.Ok(new { count = n });
        });

        // BR-LOW-02 وBR-LOW-03: الإجراء على الملف المصعَّد يختاره مدير المدير أو الموارد البشرية، ويُسجَّل معتمده
        api.MapPost("/lowperf/{fid:int}/action", async (HttpContext ctx, int fid, EscActionReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var f = await db.QuerySingleOrDefaultAsync<(int CycleEmployeeId, bool Escalated, string State)>("SELECT CycleEmployeeId, Escalated, [State] FROM dbo.LowPerfFiles WHERE Id = @fid", new { fid }, tx);
            if (f.CycleEmployeeId == 0) throw NotFound("الملف غير موجود.");
            var r = await Planning.LoadRecord(db, f.CycleEmployeeId, tx);
            var roles = await Planning.RolesFor(db, me, r, tx);
            if (roles.Employee || roles.Manager || !(roles.NextLevel || me.Has("specialist"))) throw Forbidden("يختار الإجراء مدير المدير المباشر أو الموارد البشرية.");
            if (!f.Escalated) throw Bad("الملف غير مصعَّد.");
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ListItems WHERE ListCode = 'esc_action' AND Code = @a", new { a = req.Action }, tx) == 0) throw Bad("اختر الإجراء.");
            var note = (req.Note ?? "").Trim();
            if (note == "") throw Bad("اكتب مبرر الإجراء ومرجع اعتماده.");
            await db.ExecuteAsync("UPDATE dbo.LowPerfFiles SET [Action] = @a, ActionNote = @note, ActionBy = @u, ActionAt = @now WHERE Id = @fid",
                new { a = req.Action, note, u = me.UserId, now = AppClock.UtcNow, fid }, tx);
            await Audit(db, tx, me, "اختيار إجراء ملف الأداء المصعَّد (BR-LOW-02)", "lowperf", fid, await Planning.EmployeeName(db, r.EmployeeId, tx), after: new { req.Action, note });
            await tx.CommitAsync();
            return Results.NoContent();
        });
    }

    public sealed class PayRow
    {
        public string EmployeeNo { get; set; } = "";
        public string FullName { get; set; } = "";
        public string? ExecName { get; set; }
        public int Final { get; set; }
        public int? Prelim { get; set; }
        public string Eligible { get; set; } = "";
        public DateTime? HireDate { get; set; }
        public decimal? Bonus { get; set; }
        public decimal? Raise { get; set; }
        public DateTime? Approved { get; set; }
        public DateTime? Notified { get; set; }
    }

    public sealed class TrainRow
    {
        public string EmployeeNo { get; set; } = "";
        public string FullName { get; set; } = "";
        public string? Competency { get; set; }
        public string? Element { get; set; }
        public int? Cur { get; set; }
        public int? Tgt { get; set; }
        public string? Priority { get; set; }
        public string DevGoal { get; set; } = "";
        public string Methods { get; set; } = "";
        public int? Quarter { get; set; }
        public int? Final { get; set; }
    }

    public static async Task<int> PublishEmployees(SqlConnection db, IDbTransaction tx, int cycleId)
    {
        var now = AppClock.UtcNow;
        var cycle = await db.ExecuteScalarAsync<string>("SELECT Name FROM dbo.Cycles WHERE Id = @cycleId", new { cycleId }, tx) ?? "";
        var recs = (await db.QueryAsync<(int Id, int EmployeeId)>(@"SELECT r.Id, r.EmployeeId FROM dbo.YearendReviews v JOIN dbo.CycleEmployees r ON r.Id = v.CycleEmployeeId
 WHERE r.CycleId = @cycleId AND v.FinalRating IS NOT NULL AND v.NotifiedAt IS NULL", new { cycleId }, tx)).ToList();
        foreach (var x in recs)
        {
            await db.ExecuteAsync("UPDATE dbo.YearendReviews SET NotifiedAt = @now WHERE CycleEmployeeId = @id", new { now, id = x.Id }, tx);
            await Notify.Send(db, tx, "NT-REL", x.EmployeeId, x.Id, new() { ["cycle"] = cycle }, $"rel-{x.Id}");
        }
        await db.ExecuteAsync("UPDATE dbo.CycleRelease SET PublishedEmployeesAt = @now WHERE CycleId = @cycleId", new { now, cycleId }, tx);
        await Audit(db, tx, null, "نشر النتائج للموظفين وبدء مهلة التظلم (BR-REL-01)", "cycle", cycleId, after: new { count = recs.Count });
        return recs.Count;
    }

    /// <summary>النشر للموظفين في تاريخه، وتنبيه المدير إن لم يوثّق اجتماع النتيجة خلال 10 أيام عمل من الاعتماد (BR-REL-02).</summary>
    public static async Task<int> RunJobs(SqlConnection db)
    {
        var n = 0;
        var today = AppClock.Today;
        foreach (var c in await db.QueryAsync<int>("SELECT CycleId FROM dbo.CycleRelease WHERE PublishedManagersAt IS NOT NULL AND PublishedEmployeesAt IS NULL AND EmployeesPublishOn <= @d",
                     new { d = today.ToDateTime(TimeOnly.MinValue) }))
        {
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            n += await PublishEmployees(db, tx, c);
            await tx.CommitAsync();
        }
        var holidays = await WorkDays.Holidays(db);
        var pending = await db.QueryAsync<(int Id, DateTime ApprovedAt)>(@"SELECT r.Id, v.FinalApprovedAt FROM dbo.YearendReviews v JOIN dbo.CycleEmployees r ON r.Id = v.CycleEmployeeId
 JOIN dbo.CycleRelease cr ON cr.CycleId = r.CycleId WHERE v.FinalApprovedAt IS NOT NULL AND v.MeetingAt IS NULL AND cr.PublishedManagersAt IS NOT NULL");
        foreach (var p in pending)
        {
            var days = WorkDays.Between(DateOnly.FromDateTime(p.ApprovedAt.AddHours(3)), today, holidays);
            if (days < 10) continue;
            var r = await Planning.LoadRecord(db, p.Id);
            await Notify.ToManager(db, null, "NT-RELX", r, new() { ["days"] = days.ToString() }, $"relx-{p.Id}");
            n++;
        }
        return n;
    }
}
