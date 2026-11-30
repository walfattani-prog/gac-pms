using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

public record YAttachReq(string? ItemType, int? ItemKey, string? FileName, string? ContentType, string? Base64);
public record YSelfItemReq(string ItemType, int ItemKey, int? SelfRating, string? SelfNote);
public record YearendSelfReq(bool Submit, string? Summary, List<YSelfItemReq>? Items, List<YAttachReq>? Attachments);
public record YItemReq(string ItemType, int ItemKey, decimal? Actual, string? Outcome, string? Evidence, int? Rating, string? Justification);
public record YCompNoteReq(int CompetencyId, string? Justification);
public record YearendReq(bool Submit, List<YItemReq>? Items, List<YCompNoteReq>? Competencies, string? DevAssessment, string? NextSteps, string? RecommendedAction, List<YAttachReq>? Attachments);
public record YAdjustReq(string ItemType, int ItemKey, int Rating, string? Reason);
public record SickLeaveReq(int? Days, string? Reason);
public record ExtraScoreReq(string? EmployeeNo, string? ElementCode, decimal Score);
public record ExtraScoresReq(List<ExtraScoreReq>? Scores);

/// <summary>
/// تقييم نهاية العام (PR-06): تقييم ذاتي اختياري لا يدخل في الاحتساب (BR-YE-01)، ثم تقييم المدير المباشر بالمنجز الفعلي والدليل
/// للأهداف الذكية ومستويات بقية البنود والمبررات (BR-YE-02 إلى BR-YE-04)، مع احتساب لحظي يراه المدير ومديره والموارد البشرية فقط
/// (BR-YE-05، BR-YE-07)، ثم مراجعة مدير المدير بالتعديل على مستوى البند بسبب أو الإعادة أو الاعتماد (BR-YE-06، US-21).
/// </summary>
public static class Yearend
{
    private static readonly string[] Hr = ["specialist", "hr_exec", "admin"];
    private static readonly string[] Locked = ["awaiting_next_level", "approved"];
    private const int MaxFileBytes = 5 * 1024 * 1024;
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf", [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg",
    };

    // ---------------------------------------------------------------- القالب: ما يُقيَّم لهذا الموظف
    public sealed class TItem
    {
        public string ItemType { get; set; } = "";
        public int ItemKey { get; set; }
        public string Title { get; set; } = "";
        public string Group { get; set; } = "";
        public string Kind { get; set; } = ""; // smart | binary | qual | standard | element | extra
        public decimal? Weight { get; set; }
        public string? TargetType { get; set; }
        public decimal? TargetValue { get; set; }
        public string? Direction { get; set; }
        public List<OutcomeOpt> Outcomes { get; set; } = [];
        public int? CompetencyId { get; set; }
        public string? CompetencyName { get; set; }
        public int MaxRating { get; set; }
        public string? ExtraCode { get; set; }
        public decimal? ExtraMax { get; set; }
    }
    public sealed record OutcomeOpt(string Outcome, int Level);
    public sealed record LevelEl(string Code, string Name, decimal Weight, decimal MaxScore);

    public sealed class Template
    {
        public List<TItem> Items { get; } = [];
        public List<LevelEl> Elements { get; } = [];
        public bool HasGoals { get; set; }
        public bool HasStandards { get; set; }
    }

    public static async Task<Template> LoadTemplate(SqlConnection db, RecordRow r, IDbTransaction? tx)
    {
        var t = new Template();
        var level = await db.QuerySingleOrDefaultAsync<LevelRow>("SELECT Code, Name, HasGoals, HasStandards, IsLeader, SortOrder FROM dbo.JobLevels WHERE CycleId = @c AND Code = @l",
            new { c = r.CycleId, l = r.LevelCode }, tx);
        if (level is null) return t;
        t.HasGoals = level.HasGoals; t.HasStandards = level.HasStandards;
        t.Elements.AddRange(await db.QueryAsync<LevelEl>("SELECT Code, Name, Weight, MaxScore FROM dbo.LevelElements WHERE CycleId = @c AND LevelCode = @l ORDER BY SortOrder",
            new { c = r.CycleId, l = r.LevelCode }, tx));
        if (level.HasGoals)
        {
            var goals = (await db.QueryAsync<GoalRow>("SELECT g.Id, g.Kind, g.SortOrder, CASE WHEN g.Kind = 'qual' THEN N'هدف نوعي: ' + ISNULL(q.Title, N'') ELSE g.[Text] END AS [Text], g.QualGoalId, g.TargetType, g.TargetValue, g.Direction, g.Weight FROM dbo.Goals g LEFT JOIN dbo.QualGoals q ON q.Id = g.QualGoalId WHERE g.CycleEmployeeId = @id ORDER BY g.SortOrder",
                new { id = r.Id }, tx)).ToList();
            var outs = (await db.QueryAsync<OutcomeRow>("SELECT m.GoalId, m.SortOrder, m.Outcome, m.[Level] FROM dbo.GoalOutcomeMap m JOIN dbo.Goals g ON g.Id = m.GoalId WHERE g.CycleEmployeeId = @id ORDER BY m.SortOrder",
                new { id = r.Id }, tx)).ToLookup(o => o.GoalId);
            foreach (var g in goals)
            {
                var binary = g.Kind == "smart" && (g.TargetType == "binary" || g.TargetValue == 0);
                t.Items.Add(new TItem
                {
                    ItemType = "goal", ItemKey = g.SortOrder, Title = g.Text, Group = "الأهداف", Kind = g.Kind == "qual" ? "qual" : binary ? "binary" : "smart",
                    Weight = g.Weight, TargetType = g.TargetType, TargetValue = g.TargetValue, Direction = g.Direction, MaxRating = 5,
                    Outcomes = outs[g.Id].Select(o => new OutcomeOpt(o.Outcome, o.Level)).ToList(),
                });
            }
        }
        if (level.HasStandards)
            foreach (var s in await db.QueryAsync<(int Id, string Name)>("SELECT Id, Name FROM dbo.PerfStandards WHERE IsActive = 1 ORDER BY SortOrder", transaction: tx))
                t.Items.Add(new TItem { ItemType = "standard", ItemKey = s.Id, Title = s.Name, Group = "معايير الأداء", Kind = "standard", MaxRating = 5 });
        foreach (var e in await db.QueryAsync<(int Id, string Name, int CompetencyId, string Competency)>(@"SELECT el.Id, el.Name, c.Id, c.Name FROM dbo.RecordCompetencies rc
 JOIN dbo.Competencies c ON c.Id = rc.CompetencyId JOIN dbo.CompetencyElements el ON el.CompetencyId = c.Id AND el.IsActive = 1
 WHERE rc.CycleEmployeeId = @id ORDER BY c.Kind, c.SortOrder, el.SortOrder", new { id = r.Id }, tx))
            t.Items.Add(new TItem { ItemType = "element", ItemKey = e.Id, Title = e.Name, Group = "الجدارات", Kind = "element", CompetencyId = e.CompetencyId, CompetencyName = e.Competency, MaxRating = 3 });
        var i = 0;
        foreach (var x in t.Elements.Where(x => x.Code is not ("goals" or "standards" or "competencies")))
            t.Items.Add(new TItem { ItemType = "extra", ItemKey = ++i, Title = x.Name, Group = "عناصر إضافية", Kind = "extra", ExtraCode = x.Code, ExtraMax = x.MaxScore, Weight = x.Weight });
        return t;
    }

    // ---------------------------------------------------------------- الاحتساب على القالب
    public sealed class ItemState
    {
        public string ItemType { get; set; } = "";
        public int ItemKey { get; set; }
        public int? SelfRating { get; set; }
        public string SelfNote { get; set; } = "";
        public decimal? Actual { get; set; }
        public string? Outcome { get; set; }
        public string Evidence { get; set; } = "";
        public decimal? Achievement { get; set; }
        public int? Rating { get; set; }
        public string Justification { get; set; } = "";
        public int? OriginalRating { get; set; }
        public int? AdjustedBy { get; set; }
        public string AdjustReason { get; set; } = "";
    }

    public sealed class Result
    {
        public Dictionary<string, int?> Levels { get; } = [];
        public Dictionary<string, decimal?> Achievements { get; } = [];
        public Dictionary<int, decimal> Competencies { get; } = [];
        public List<object> Elements { get; } = [];
        public decimal? Score { get; set; }
        public int? CalcRating { get; set; }
        public int? Rating { get; set; }
        public string CapReason { get; set; } = "";
        public int Rated { get; set; }
        public int Total { get; set; }
        public List<Issue> Issues { get; } = [];
    }

    public static string Key(string type, int key) => $"{type}:{key}";

    public static Result Compute(Template t, IReadOnlyDictionary<string, ItemState> items, IReadOnlyDictionary<int, string> compNotes, IReadOnlyDictionary<string, decimal> extras,
        ISet<string> evidenceFiles, int? cap, string capReason)
    {
        var res = new Result { Total = t.Items.Count };
        foreach (var it in t.Items)
        {
            var k = Key(it.ItemType, it.ItemKey);
            items.TryGetValue(k, out var s);
            int? level = null;
            decimal? ach = null;
            switch (it.Kind)
            {
                case "smart":
                    ach = Calc.Achievement(it.Direction, it.TargetValue, s?.Actual);
                    level = ach is decimal a ? Calc.GoalLevel(a) : null;
                    break;
                case "binary":
                    level = it.Outcomes.FirstOrDefault(o => o.Outcome == s?.Outcome)?.Level;
                    break;
                case "extra":
                    if (extras.TryGetValue(it.ExtraCode!, out var sc)) { ach = Calc.Extra(sc, it.ExtraMax ?? 0); level = 0; }
                    break;
                default:
                    level = s?.Rating is int rr && rr >= 1 && rr <= it.MaxRating ? rr : null;
                    break;
            }
            // تعديل مدير المدير يحل محل المستوى على مستوى البند (BR-YE-06)
            if (s?.AdjustedBy is not null && s.Rating is int adj && it.Kind != "extra") level = adj;
            res.Levels[k] = it.Kind == "extra" ? null : level;
            res.Achievements[k] = ach;
            if (level is not null) res.Rated++;

            var title = it.Title.Length > 50 ? it.Title[..50] + "…" : it.Title;
            if (level is null)
                res.Issues.Add(new("BR-YE-02", it.Kind == "extra" ? $"لم تُستقبل نتيجة العنصر «{it.Title}» بعد (BR-YE-08)." : $"لم يُقيَّم: {title}", true));
            if (it.Kind is "smart" or "binary")
            {
                if (it.Kind == "smart" && s?.Actual is null) res.Issues.Add(new("BR-YE-04", $"أدخل المنجز الفعلي: {title}", true));
                if (it.Kind == "binary" && string.IsNullOrWhiteSpace(s?.Outcome)) res.Issues.Add(new("BR-YE-04", $"اختر النتيجة من جدول الهدف: {title}", true));
                if (string.IsNullOrWhiteSpace(s?.Evidence) && !evidenceFiles.Contains(k)) res.Issues.Add(new("BR-YE-04", $"أرفق الدليل أو اكتب مرجع البيانات: {title}", true));
            }
            if (it.ItemType is "goal" or "standard" && level is 1 or 2 or 4 or 5 && string.IsNullOrWhiteSpace(s?.Justification))
                res.Issues.Add(new("BR-YE-03", $"المبرر إلزامي للتقييم {level}: {title}", true));
        }

        // BR-YE-03: مبرر كل جدارة قُيّم أي من عناصرها 1 أو 3
        foreach (var g in t.Items.Where(i => i.Kind == "element").GroupBy(i => (Id: i.CompetencyId!.Value, Name: i.CompetencyName ?? "")))
        {
            var lv = g.Select(i => res.Levels[Key(i.ItemType, i.ItemKey)]).ToList();
            if (lv.Any(l => l is 1 or 3) && string.IsNullOrWhiteSpace(compNotes.GetValueOrDefault(g.Key.Id)))
                res.Issues.Add(new("BR-YE-03", $"المبرر إلزامي لجدارة «{g.Key.Name}» لأن أحد عناصرها قُيّم {(lv.Contains(1) ? 1 : 3)}.", true));
            if (lv.All(l => l is not null)) res.Competencies[g.Key.Id] = Calc.Competency(lv.Select(l => l!.Value));
        }

        // النسب والنتيجة (BR-CAL-04 إلى BR-CAL-08)
        var complete = true;
        var parts = new List<(decimal Ratio, decimal Weight)>();
        foreach (var el in t.Elements)
        {
            decimal? ratio = null;
            switch (el.Code)
            {
                case "goals":
                    var gs = t.Items.Where(i => i.ItemType == "goal").ToList();
                    if (gs.Count > 0 && gs.All(i => res.Levels[Key(i.ItemType, i.ItemKey)] is not null))
                        ratio = Calc.Goals(gs.Select(i => (res.Levels[Key(i.ItemType, i.ItemKey)]!.Value, i.Weight ?? 0)));
                    break;
                case "standards":
                    var ss = t.Items.Where(i => i.ItemType == "standard").ToList();
                    if (ss.Count > 0 && ss.All(i => res.Levels[Key(i.ItemType, i.ItemKey)] is not null))
                        ratio = Calc.Standards(ss.Select(i => res.Levels[Key(i.ItemType, i.ItemKey)]!.Value));
                    break;
                case "competencies":
                    var compCount = t.Items.Where(i => i.Kind == "element").Select(i => i.CompetencyId).Distinct().Count();
                    if (compCount > 0 && res.Competencies.Count == compCount) ratio = Calc.Competencies(res.Competencies.Values);
                    break;
                default:
                    var x = t.Items.FirstOrDefault(i => i.ExtraCode == el.Code);
                    ratio = x is null ? null : res.Achievements[Key(x.ItemType, x.ItemKey)];
                    break;
            }
            res.Elements.Add(new { el.Code, el.Name, el.Weight, ratio });
            if (ratio is decimal rt) parts.Add((rt, el.Weight)); else complete = false;
        }
        if (complete && parts.Count > 0)
        {
            res.Score = Calc.Final(parts);
            res.CalcRating = Calc.Rating(res.Score.Value);
            res.Rating = Calc.Capped(res.CalcRating.Value, cap);
            if (res.Rating != res.CalcRating) res.CapReason = capReason;
        }
        return res;
    }

    /// <summary>القيد الواجب على السجل (BR-CAL-11): SC-06 سقف 2 إذا زادت الإجازات المرضية على 100 يوم في الدورة.</summary>
    public static (int? Cap, string Reason) CapFor(RecordRow r) =>
        r.SickLeaveDays is int d && d > 100 ? (2, $"SC-06: إجازات مرضية {d} يوماً في الدورة (سقف التقييم 2)") : (null, "");

    // ---------------------------------------------------------------- القراءة والكتابة
    public sealed class ReviewRow
    {
        public int Id { get; set; }
        public int CycleEmployeeId { get; set; }
        public string State { get; set; } = "";
        public string SelfState { get; set; } = "";
        public string SelfSummary { get; set; } = "";
        public DateTime? SelfSubmittedAt { get; set; }
        public int PlanVersion { get; set; }
        public string DevAssessment { get; set; } = "";
        public string NextSteps { get; set; } = "";
        public string? RecommendedAction { get; set; }
        public decimal? Score { get; set; }
        public int? CalcRating { get; set; }
        public int? Rating { get; set; }
        public string CapReason { get; set; } = "";
        public DateTime? SubmittedAt { get; set; }
        public DateTime? ApprovedAt { get; set; }
    }

    private sealed record Phase(bool CycleOpen, bool IsOpen, DateTime OpensOn, DateTime ClosesOn, string Name, DateTime SelfUntil);

    private static async Task<Phase?> PhaseOf(SqlConnection db, int cycleId, IDbTransaction? tx)
    {
        var p = await db.QuerySingleOrDefaultAsync<(string Status, bool IsOpen, DateTime OpensOn, DateTime ClosesOn, string Name, DateTime? SelfUntil)>(
            @"SELECT c.[Status], p.IsOpen, p.OpensOn, p.ClosesOn, p.Name, s.SelfAssessmentUntil FROM dbo.Cycles c JOIN dbo.CyclePhases p ON p.CycleId = c.Id AND p.Code = 'yearend'
 JOIN dbo.CycleSettings s ON s.CycleId = c.Id WHERE c.Id = @cycleId", new { cycleId }, tx);
        return p.Name is null ? null : new(p.Status == "open", p.IsOpen, p.OpensOn, p.ClosesOn, p.Name, p.SelfUntil ?? p.OpensOn.AddDays(9));
    }

    private static async Task<ReviewRow?> LoadReview(SqlConnection db, int recordId, IDbTransaction? tx) =>
        await db.QuerySingleOrDefaultAsync<ReviewRow>("SELECT * FROM dbo.YearendReviews WHERE CycleEmployeeId = @recordId", new { recordId }, tx);

    private static async Task<int> Ensure(SqlConnection db, IDbTransaction tx, RecordRow r)
    {
        var id = await db.ExecuteScalarAsync<int?>("SELECT Id FROM dbo.YearendReviews WHERE CycleEmployeeId = @id", new { id = r.Id }, tx);
        return id ?? await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.YearendReviews (CycleEmployeeId, [State], PlanVersion, CreatedAt, UpdatedAt) OUTPUT INSERTED.Id
 VALUES (@id, 'not_started', @v, @now, @now)", new { id = r.Id, v = r.PlanVersion, now = AppClock.UtcNow }, tx);
    }

    private static async Task<Dictionary<string, ItemState>> Items(SqlConnection db, int reviewId, IDbTransaction? tx) =>
        (await db.QueryAsync<ItemState>("SELECT * FROM dbo.YearendItems WHERE ReviewId = @reviewId", new { reviewId }, tx)).ToDictionary(x => Key(x.ItemType, x.ItemKey));

    private static async Task<Dictionary<int, string>> CompNotes(SqlConnection db, int reviewId, IDbTransaction? tx) =>
        (await db.QueryAsync<(int CompetencyId, string Justification)>("SELECT CompetencyId, Justification FROM dbo.YearendCompetencyNotes WHERE ReviewId = @reviewId", new { reviewId }, tx))
            .ToDictionary(x => x.CompetencyId, x => x.Justification);

    private static async Task<Dictionary<string, decimal>> Extras(SqlConnection db, int recordId, IDbTransaction? tx) =>
        (await db.QueryAsync<(string ElementCode, decimal Score)>("SELECT ElementCode, Score FROM dbo.ExtraScores WHERE CycleEmployeeId = @recordId", new { recordId }, tx))
            .ToDictionary(x => x.ElementCode, x => x.Score);

    private static async Task<HashSet<string>> EvidenceFiles(SqlConnection db, int reviewId, IDbTransaction? tx) =>
        (await db.QueryAsync<(string ItemType, int ItemKey)>("SELECT ItemType, ItemKey FROM dbo.YearendAttachments WHERE ReviewId = @reviewId AND Owner = 'manager' AND ItemType IS NOT NULL", new { reviewId }, tx))
            .Select(x => Key(x.ItemType, x.ItemKey)).ToHashSet();

    /// <summary>يحسب ويحفظ النتيجة ومستويات البنود المحسوبة.</summary>
    private static async Task<Result> Recompute(SqlConnection db, IDbTransaction tx, RecordRow r, int reviewId)
    {
        var t = await LoadTemplate(db, r, tx);
        var (cap, why) = CapFor(r);
        var res = Compute(t, await Items(db, reviewId, tx), await CompNotes(db, reviewId, tx), await Extras(db, r.Id, tx), await EvidenceFiles(db, reviewId, tx), cap, why);
        foreach (var it in t.Items.Where(i => i.Kind is "smart" or "binary"))
        {
            var k = Key(it.ItemType, it.ItemKey);
            await db.ExecuteAsync("UPDATE dbo.YearendItems SET Achievement = @a, Rating = CASE WHEN AdjustedBy IS NULL THEN @l ELSE Rating END WHERE ReviewId = @reviewId AND ItemType = @type AND ItemKey = @key",
                new { a = res.Achievements[k], l = res.Levels[k], reviewId, type = it.ItemType, key = it.ItemKey }, tx);
        }
        await db.ExecuteAsync("UPDATE dbo.YearendReviews SET Score = @s, CalcRating = @c, Rating = @rt, CapReason = @why, UpdatedAt = @now WHERE Id = @reviewId",
            new { s = res.Score, c = res.CalcRating, rt = res.Rating, why = res.CapReason, now = AppClock.UtcNow, reviewId }, tx);
        return res;
    }

    private static async Task Log(SqlConnection db, IDbTransaction tx, Session me, int recordId, string action, string from, string to, int? behalf, string note) =>
        await db.ExecuteAsync(@"INSERT INTO dbo.WfLog (CycleEmployeeId, Stage, Action, FromState, ToState, ActorUserId, OnBehalfOfEmployeeId, Note, At)
 VALUES (@recordId, 'yearend', @action, @from, @to, @u, @behalf, @note, @now)", new { recordId, action, from, to, u = me.UserId, behalf, note, now = AppClock.UtcNow }, tx);

    private static async Task<string> Next(SqlConnection db, IDbTransaction tx, string action, string from) =>
        await db.QuerySingleOrDefaultAsync<string>("SELECT ToState FROM dbo.WfTransitions WHERE Stage = 'yearend' AND Action = @action AND FromState = @from", new { action, from }, tx)
        ?? throw Bad("هذا الإجراء غير متاح في حالة التقييم الحالية.");

    private static async Task SaveFiles(SqlConnection db, IDbTransaction tx, int reviewId, string owner, List<YAttachReq>? files, int userId)
    {
        var list = files ?? [];
        var existing = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.YearendAttachments WHERE ReviewId = @reviewId", new { reviewId }, tx);
        if (existing + list.Count > 20) throw Bad("الحد الأقصى 20 مرفقاً للتقييم.");
        foreach (var a in list)
        {
            var name = Path.GetFileName((a.FileName ?? "").Trim());
            if (name == "" || !Types.TryGetValue(Path.GetExtension(name), out var type)) throw Bad($"نوع المرفق «{name}» غير مسموح. المسموح: PDF وWord وExcel وPowerPoint والصور.");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(a.Base64 ?? ""); } catch (FormatException) { throw Bad($"تعذّرت قراءة المرفق «{name}»."); }
            if (bytes.Length == 0 || bytes.Length > MaxFileBytes) throw Bad($"حجم المرفق «{name}» يتجاوز 5 ميجابايت أو فارغ.");
            await db.ExecuteAsync(@"INSERT INTO dbo.YearendAttachments (ReviewId, Owner, ItemType, ItemKey, FileName, ContentType, SizeBytes, Content, UploadedBy, UploadedAt)
 VALUES (@reviewId, @owner, @t, @k, @n, @type, @s, @c, @u, @now)", new { reviewId, owner, t = a.ItemType, k = a.ItemKey, n = name.Length > 200 ? name[^200..] : name, type, s = bytes.Length, c = bytes, u = userId, now = AppClock.UtcNow }, tx);
        }
    }

    private static async Task<int?> NextLevelOf(SqlConnection db, RecordRow r, IDbTransaction? tx) =>
        r.ManagerId is int m ? await db.ExecuteScalarAsync<int?>("SELECT ManagerId FROM dbo.Employees WHERE Id = @m", new { m }, tx) : null;

    /// <summary>مدير المدير يراجع؛ وإن لم يوجد فمختص إدارة الأداء.</summary>
    private static async Task<bool> CanReview(SqlConnection db, Session me, RecordRow r, Planning.Roles roles, IDbTransaction? tx) =>
        !roles.Employee && !roles.Manager && (roles.NextLevel || (me.Has("specialist") && await NextLevelOf(db, r, tx) is null));

    public static void Map(RouteGroupBuilder api)
    {
        // التقييم الذاتي (US-18، BR-YE-01)
        api.MapPut("/planning/records/{id:int}/yearend/self", async (HttpContext ctx, int id, YearendSelfReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var r = await Planning.LoadRecord(db, id, tx);
            if (me.EmployeeId != r.EmployeeId) throw Forbidden("التقييم الذاتي للموظف نفسه.");
            var phase = await PhaseOf(db, r.CycleId, tx) ?? throw Bad("لا توجد مرحلة تقييم نهاية العام.");
            if (!phase.CycleOpen || !phase.IsOpen) throw Bad("مرحلة تقييم نهاية العام غير مفتوحة.");
            if (AppClock.Today.ToDateTime(TimeOnly.MinValue) > phase.SelfUntil) throw Bad($"انتهى موعد التقييم الذاتي في {phase.SelfUntil:yyyy-MM-dd} (BR-YE-01).");
            var rid = await Ensure(db, tx, r);
            var rv = (await LoadReview(db, id, tx))!;
            if (rv.SelfState == "submitted") throw Bad("قدّمت تقييمك الذاتي من قبل.");
            if (Locked.Contains(rv.State)) throw Bad("رفع المدير التقييم؛ لا يُعدَّل التقييم الذاتي بعده.");
            var t = await LoadTemplate(db, r, tx);
            foreach (var x in req.Items ?? [])
            {
                var it = t.Items.FirstOrDefault(i => i.ItemType == x.ItemType && i.ItemKey == x.ItemKey && i.Kind != "extra");
                if (it is null) continue;
                if (x.SelfRating is int sr && (sr < 1 || sr > it.MaxRating)) throw Bad($"التقييم الذاتي لـ «{it.Title}» من 1 إلى {it.MaxRating}.");
                await Upsert(db, tx, rid, it.ItemType, it.ItemKey, "SelfRating = @sr, SelfNote = @sn", new { sr = x.SelfRating, sn = (x.SelfNote ?? "").Trim() });
            }
            await SaveFiles(db, tx, rid, "self", req.Attachments, me.UserId);
            var state = req.Submit ? "submitted" : "draft";
            await db.ExecuteAsync("UPDATE dbo.YearendReviews SET SelfState = @state, SelfSummary = @sum, SelfSubmittedAt = CASE WHEN @submit = 1 THEN @now ELSE SelfSubmittedAt END, UpdatedAt = @now WHERE Id = @rid",
                new { state, sum = (req.Summary ?? "").Trim(), submit = req.Submit ? 1 : 0, now = AppClock.UtcNow, rid }, tx);
            await Audit(db, tx, me, req.Submit ? "تقديم التقييم الذاتي" : "حفظ مسودة التقييم الذاتي", "yearend", id, await Planning.EmployeeName(db, r.EmployeeId, tx));
            if (req.Submit) await Notify.ToManager(db, tx, "NT-SELF", r);
            await tx.CommitAsync();
            return Results.Ok(new { selfState = state });
        });

        // تقييم المدير: حفظ أو رفع (US-19، US-20، BR-YE-02 إلى BR-YE-04، BR-YE-08)
        api.MapPut("/planning/records/{id:int}/yearend", async (HttpContext ctx, int id, YearendReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var r = await Planning.LoadRecord(db, id, tx);
            var roles = await Planning.RolesFor(db, me, r, tx);
            if (!roles.Manager) throw Forbidden("يقيّم المدير المباشر أو من يفوّضه.");
            var phase = await PhaseOf(db, r.CycleId, tx) ?? throw Bad("لا توجد مرحلة تقييم نهاية العام.");
            if (!phase.CycleOpen || !phase.IsOpen) throw Bad("مرحلة تقييم نهاية العام غير مفتوحة.");
            if (!r.IsIncluded || r.State != "approved") throw Bad("لا يُقيَّم إلا من اعتُمد تخطيط أدائه.");
            if (r.Frozen) throw Bad($"لا تقييم: العمل الفعلي في الدورة {r.WorkedDays} يوماً، أقل من 6 أشهر (SC-08، SC-11).");
            var rid = await Ensure(db, tx, r);
            var rv = (await LoadReview(db, id, tx))!;
            var to = await Next(db, tx, req.Submit ? "submit" : "save", rv.State);

            var t = await LoadTemplate(db, r, tx);
            var before = await Snapshot(db, rid, tx);
            await Write(db, tx, rid, t, req);
            await SaveFiles(db, tx, rid, "manager", req.Attachments, me.UserId);
            var action = req.RecommendedAction is { Length: > 0 } ra && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ListItems WHERE ListCode = 'action' AND Code = @ra", new { ra }, tx) > 0 ? ra : null;
            await db.ExecuteAsync("UPDATE dbo.YearendReviews SET DevAssessment = @dev, NextSteps = @next, RecommendedAction = @action, PlanVersion = @v WHERE Id = @rid",
                new { dev = (req.DevAssessment ?? "").Trim(), next = (req.NextSteps ?? "").Trim(), action, v = r.PlanVersion, rid }, tx);
            var res = await Recompute(db, tx, r, rid);

            if (req.Submit)
            {
                var issues = res.Issues.ToList();
                if ((req.DevAssessment ?? "").Trim() == "") issues.Add(new("US-20", "قيّم إنجاز خطة التطوير.", true));
                if ((req.NextSteps ?? "").Trim() == "") issues.Add(new("US-20", "حدّد الخطوات القادمة.", true));
                if (action is null) issues.Add(new("US-20", "اختر الإجراء الموصى به.", true));
                if (rv.SelfState != "submitted" && AppClock.Today.ToDateTime(TimeOnly.MinValue) <= phase.SelfUntil)
                    issues.Add(new("BR-YE-01", $"لم يقدّم الموظف تقييمه الذاتي بعد؛ يُرفع التقييم بعد تقديمه أو بعد {phase.SelfUntil:yyyy-MM-dd}.", true));
                if (issues.Count > 0) throw new RuleException(issues);
                await db.ExecuteAsync("UPDATE dbo.YearendReviews SET SubmittedBy = @u, SubmittedAt = @now, OnBehalfOfEmployeeId = @behalf WHERE Id = @rid",
                    new { u = me.UserId, now = AppClock.UtcNow, behalf = roles.ManagerActingFor, rid }, tx);
            }
            await db.ExecuteAsync("UPDATE dbo.YearendReviews SET [State] = @to WHERE Id = @rid", new { to, rid }, tx);
            await Log(db, tx, me, id, req.Submit ? "submit" : "save", rv.State, to, roles.ManagerActingFor, "");
            var name = await Planning.EmployeeName(db, r.EmployeeId, tx);
            await Audit(db, tx, me, req.Submit ? "رفع تقييم نهاية العام لمدير المدير" : "حفظ مسودة تقييم نهاية العام", "yearend", id, name, before, await Snapshot(db, rid, tx));
            if (req.Submit)
            {
                var nl = await NextLevelOf(db, r, tx);
                var vars = new Dictionary<string, string> { ["author"] = me.DisplayName };
                if (nl is int n) await Notify.Planning(db, tx, "NT-08", r, n, vars); else await LowPerf.ToSpecialists(db, tx, "NT-08", r, vars);
            }
            await tx.CommitAsync();
            return Results.Ok(new { state = to, calc = View(res) });
        });

        // الاحتساب اللحظي أثناء الإدخال دون حفظ (BR-YE-05)
        api.MapPost("/planning/records/{id:int}/yearend/preview", async (HttpContext ctx, int id, YearendReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var r = await Planning.LoadRecord(db, id);
            var roles = await Planning.RolesFor(db, me, r);
            if (!(roles.Manager || roles.NextLevel)) throw Forbidden();
            var t = await LoadTemplate(db, r, null);
            var rv = await LoadReview(db, id, null);
            var saved = rv is null ? new Dictionary<string, ItemState>() : await Items(db, rv.Id, null);
            var items = new Dictionary<string, ItemState>(saved);
            foreach (var x in req.Items ?? [])
            {
                var k = Key(x.ItemType, x.ItemKey);
                var s = items.TryGetValue(k, out var e) ? e : new ItemState { ItemType = x.ItemType, ItemKey = x.ItemKey };
                if (s.AdjustedBy is null) { s.Actual = x.Actual; s.Outcome = x.Outcome; s.Rating = x.Rating; }
                s.Evidence = x.Evidence ?? ""; s.Justification = x.Justification ?? "";
                items[k] = s;
            }
            var notes = (req.Competencies ?? []).ToDictionary(c => c.CompetencyId, c => c.Justification ?? "");
            var files = rv is null ? new HashSet<string>() : await EvidenceFiles(db, rv.Id, null);
            foreach (var a in req.Attachments ?? []) if (a.ItemType is string at && a.ItemKey is int ak) files.Add(Key(at, ak));
            var (cap, why) = CapFor(r);
            return Results.Ok(View(Compute(t, items, notes, await Extras(db, r.Id, null), files, cap, why)));
        });

        // مدير المدير: تعديل على مستوى البند بسبب إلزامي يراه المدير (BR-YE-06)
        api.MapPost("/planning/records/{id:int}/yearend/adjust", async (HttpContext ctx, int id, YAdjustReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var r = await Planning.LoadRecord(db, id, tx);
            var roles = await Planning.RolesFor(db, me, r, tx);
            if (!await CanReview(db, me, r, roles, tx)) throw Forbidden("يعدّل مدير المدير المباشر.");
            var rv = await LoadReview(db, id, tx) ?? throw Bad("لا يوجد تقييم.");
            await Next(db, tx, "adjust", rv.State);
            var reason = (req.Reason ?? "").Trim();
            if (reason == "") throw Bad("السبب إلزامي لتعديل مدير المدير (BR-YE-06).");
            var t = await LoadTemplate(db, r, tx);
            var it = t.Items.FirstOrDefault(i => i.ItemType == req.ItemType && i.ItemKey == req.ItemKey && i.Kind != "extra") ?? throw NotFound("البند غير موجود.");
            if (req.Rating < 1 || req.Rating > it.MaxRating) throw Bad($"المستوى من 1 إلى {it.MaxRating}.");
            var current = await db.QuerySingleOrDefaultAsync<int?>("SELECT Rating FROM dbo.YearendItems WHERE ReviewId = @rid AND ItemType = @t AND ItemKey = @k", new { rid = rv.Id, t = it.ItemType, k = it.ItemKey }, tx);
            await db.ExecuteAsync(@"UPDATE dbo.YearendItems SET OriginalRating = ISNULL(OriginalRating, Rating), Rating = @rating, AdjustedBy = @u, AdjustReason = @reason
 WHERE ReviewId = @rid AND ItemType = @t AND ItemKey = @k", new { rating = req.Rating, u = me.UserId, reason, rid = rv.Id, t = it.ItemType, k = it.ItemKey }, tx);
            var res = await Recompute(db, tx, r, rv.Id);
            await Log(db, tx, me, id, "adjust", rv.State, rv.State, null, $"{it.Title}: {current} ← {req.Rating}. {reason}");
            await Audit(db, tx, me, "تعديل مدير المدير على بند في التقييم", "yearend", id, await Planning.EmployeeName(db, r.EmployeeId, tx), new { item = it.Title, rating = current }, new { item = it.Title, rating = req.Rating }, reason);
            await Notify.ToManager(db, tx, "NT-08A", r, new() { ["author"] = me.DisplayName, ["note"] = reason });
            await tx.CommitAsync();
            return Results.Ok(View(res));
        });

        api.MapPost("/planning/records/{id:int}/yearend/return", (HttpContext ctx, int id, ReasonReq req) => Decide(ctx, id, "return", req.Reason));
        api.MapPost("/planning/records/{id:int}/yearend/approve", (HttpContext ctx, int id) => Decide(ctx, id, "approve", null));
        api.MapPost("/planning/records/{id:int}/yearend/reopen", (HttpContext ctx, int id, ReasonReq req) => Decide(ctx, id, "reopen", req.Reason));

        // US-21 ومتابعة الموارد البشرية: التقييمات مرتبة مع توزيعها
        api.MapGet("/yearend/{cycleId:int}/overview", async (HttpContext ctx, int cycleId, string? view) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var acting = await ActingFor(db, me);
            var hr = me.Has(Hr) && view != "next";
            var scope = hr ? await Scope(db, me) : new HashSet<int>();
            var rows = (await db.QueryAsync<OverviewRow>(@"SELECT r.Id, r.EmployeeId, e.FullName, e.JobTitle, e.ExecDeptId, e.DepartmentId, m.FullName AS ManagerName, r.ManagerId, m.ManagerId AS NextLevelId,
 r.LevelCode, r.SpecialCase, r.InternalOnly, r.ForcedExcluded, ISNULL(v.[State], 'not_started') AS [State], ISNULL(v.SelfState, 'none') AS SelfState, v.Score, v.CalcRating, v.Rating, v.CapReason, v.SubmittedAt, v.ApprovedAt,
 (SELECT COUNT(*) FROM dbo.YearendItems i WHERE i.ReviewId = v.Id AND i.AdjustedBy IS NOT NULL) AS Adjusted
 FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId LEFT JOIN dbo.Employees m ON m.Id = r.ManagerId LEFT JOIN dbo.YearendReviews v ON v.CycleEmployeeId = r.Id
 WHERE r.CycleId = @cycleId AND r.IsIncluded = 1 AND r.[State] = 'approved'", new { cycleId })).ToList();
            rows = hr ? rows.Where(x => scope.Contains(x.EmployeeId)).ToList()
                      : rows.Where(x => x.NextLevelId is int n && acting.Contains(n) && x.EmployeeId != me.EmployeeId).ToList();
            // قبل الرفع لا يرى مدير المدير نتيجة المسودة
            if (!hr) foreach (var x in rows.Where(x => x.State is "not_started" or "manager_draft" or "returned")) { x.Score = null; x.CalcRating = null; x.Rating = null; }
            rows = rows.OrderByDescending(x => x.Score ?? -1).ThenBy(x => x.FullName).ToList();
            var dist = Enumerable.Range(1, 5).Select(l => new { rating = l, count = rows.Count(x => x.Rating == l) });
            return Results.Ok(new { rows, distribution = dist });
        });

        // SC-06: أيام الإجازة المرضية يدخلها مختص إدارة الأداء إلى أن يُربط نظام الإجازات
        api.MapPut("/planning/records/{id:int}/sick-leave", async (HttpContext ctx, int id, SickLeaveReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            var reason = Clean(req.Reason);
            if (reason == "") throw Bad("اكتب المرجع (رقم القرار أو مصدر البيانات).");
            if (req.Days is int d && d < 0) throw Bad("عدد الأيام غير صحيح.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var r = await Planning.LoadRecord(db, id, tx);
            await db.ExecuteAsync("UPDATE dbo.CycleEmployees SET SickLeaveDays = @d WHERE Id = @id", new { d = req.Days, id }, tx);
            await Audit(db, tx, me, "تسجيل أيام الإجازة المرضية (SC-05، SC-06)", "plan", id, await Planning.EmployeeName(db, r.EmployeeId, tx), r.SickLeaveDays, req.Days, reason);
            r.SickLeaveDays = req.Days;
            var rv = await LoadReview(db, id, tx);
            if (rv is not null) await Recompute(db, tx, r, rv.Id);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // BR-YE-08: استقبال درجات العناصر الإضافية (مثل 360) بالرقم الوظيفي
        api.MapPut("/cycles/{cycleId:int}/extra-scores", async (HttpContext ctx, int cycleId, ExtraScoresReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var n = 0;
            foreach (var s in req.Scores ?? [])
            {
                var rec = await db.QuerySingleOrDefaultAsync<(int Id, string? LevelCode)>(@"SELECT r.Id, r.LevelCode FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId
 WHERE r.CycleId = @cycleId AND e.EmployeeNo = @no", new { cycleId, no = (s.EmployeeNo ?? "").Trim() }, tx);
                if (rec.Id == 0) throw Bad($"الرقم الوظيفي «{s.EmployeeNo}» غير موجود في الدورة.");
                var max = await db.ExecuteScalarAsync<decimal?>("SELECT MaxScore FROM dbo.LevelElements WHERE CycleId = @cycleId AND LevelCode = @l AND Code = @c AND Code NOT IN ('goals', 'standards', 'competencies')",
                    new { cycleId, l = rec.LevelCode, c = s.ElementCode }, tx) ?? throw Bad($"العنصر «{s.ElementCode}» ليس عنصراً إضافياً لمستوى الموظف «{s.EmployeeNo}».");
                if (s.Score < 0 || s.Score > max) throw Bad($"درجة «{s.EmployeeNo}» خارج المقياس (0 إلى {max}).");
                await db.ExecuteAsync(@"MERGE dbo.ExtraScores AS t USING (SELECT @id AS CycleEmployeeId, @c AS ElementCode) AS x ON t.CycleEmployeeId = x.CycleEmployeeId AND t.ElementCode = x.ElementCode
 WHEN MATCHED THEN UPDATE SET Score = @s, EnteredBy = @u, EnteredAt = @now WHEN NOT MATCHED THEN INSERT (CycleEmployeeId, ElementCode, Score, EnteredBy, EnteredAt) VALUES (@id, @c, @s, @u, @now);",
                    new { id = rec.Id, c = s.ElementCode, s = s.Score, u = me.UserId, now = AppClock.UtcNow }, tx);
                n++;
            }
            await Audit(db, tx, me, "استقبال درجات العناصر الإضافية (BR-YE-08)", "cycle", cycleId, after: req.Scores);
            await tx.CommitAsync();
            return Results.Ok(new { count = n });
        });

        api.MapGet("/yearend/attachments/{aid:int}", async (HttpContext ctx, int aid) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var a = await db.QuerySingleOrDefaultAsync<(int RecordId, string Owner, string FileName, string ContentType, byte[] Content)>(
                "SELECT v.CycleEmployeeId, a.Owner, a.FileName, a.ContentType, a.Content FROM dbo.YearendAttachments a JOIN dbo.YearendReviews v ON v.Id = a.ReviewId WHERE a.Id = @aid", new { aid });
            if (a.Content is null) throw NotFound("المرفق غير موجود.");
            var r = await Planning.LoadRecord(db, a.RecordId);
            var roles = await Planning.RolesFor(db, me, r);
            var privileged = !roles.Employee && (roles.Manager || roles.NextLevel || me.Has(Hr));
            if (!(privileged || (roles.Employee && a.Owner == "self"))) throw Forbidden();
            return Results.File(a.Content, a.ContentType, a.FileName);
        });
    }

    private static async Task<IResult> Decide(HttpContext ctx, int id, string action, string? reason)
    {
        await using var db = await Open();
        var me = await Me(ctx, db);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var r = await Planning.LoadRecord(db, id, tx);
        var roles = await Planning.RolesFor(db, me, r, tx);
        if (action == "reopen" ? !me.Has("specialist") : !await CanReview(db, me, r, roles, tx)) throw Forbidden(action == "reopen" ? "لا تملك إعادة الفتح." : "يراجع التقييم مدير المدير المباشر.");
        var rv = await LoadReview(db, id, tx) ?? throw Bad("لا يوجد تقييم.");
        if (await db.ExecuteScalarAsync<DateTime?>("SELECT FinalApprovedAt FROM dbo.YearendReviews WHERE Id = @rid", new { rid = rv.Id }, tx) is not null)
            throw Bad("اعتُمدت النتيجة النهائية وأُقفلت؛ لا تتغير إلا بقرار تظلم أو قرار موثق (BR-REL-03).");
        var to = await Next(db, tx, action, rv.State);
        var note = Clean(reason);
        if (action != "approve" && note == "") throw Bad("اكتب السبب (BR-WF-01).");
        if (action == "approve")
        {
            var res = await Recompute(db, tx, r, rv.Id);
            if (res.Score is null) throw new RuleException(res.Issues);
            await db.ExecuteAsync("UPDATE dbo.YearendReviews SET ApprovedBy = @u, ApprovedAt = @now WHERE Id = @rid", new { u = me.UserId, now = AppClock.UtcNow, rid = rv.Id }, tx);
        }
        await db.ExecuteAsync("UPDATE dbo.YearendReviews SET [State] = @to, UpdatedAt = @now WHERE Id = @rid", new { to, now = AppClock.UtcNow, rid = rv.Id }, tx);
        await Log(db, tx, me, id, action, rv.State, to, null, note);
        var name = await Planning.EmployeeName(db, r.EmployeeId, tx);
        await Audit(db, tx, me, action switch { "approve" => "اعتماد التقييم الأولي", "return" => "إعادة التقييم للمدير", _ => "إعادة فتح التقييم" }, "yearend", id, name, reason: note);
        if (action == "return") await Notify.ToManager(db, tx, "NT-08R", r, new() { ["author"] = me.DisplayName, ["note"] = note });
        if (action == "approve") await Notify.ToManager(db, tx, "NT-08P", r, new() { ["author"] = me.DisplayName });
        await tx.CommitAsync();
        return Results.Ok(new { state = to });
    }

    private static async Task Upsert(SqlConnection db, IDbTransaction tx, int rid, string type, int key, string set, object args)
    {
        var p = new DynamicParameters(args);
        p.Add("rid", rid); p.Add("type", type); p.Add("key", key);
        if (await db.ExecuteAsync($"UPDATE dbo.YearendItems SET {set} WHERE ReviewId = @rid AND ItemType = @type AND ItemKey = @key", p, tx) == 0)
        {
            await db.ExecuteAsync("INSERT INTO dbo.YearendItems (ReviewId, ItemType, ItemKey) VALUES (@rid, @type, @key)", p, tx);
            await db.ExecuteAsync($"UPDATE dbo.YearendItems SET {set} WHERE ReviewId = @rid AND ItemType = @type AND ItemKey = @key", p, tx);
        }
    }

    private static async Task Write(SqlConnection db, IDbTransaction tx, int rid, Template t, YearendReq req)
    {
        foreach (var x in req.Items ?? [])
        {
            var it = t.Items.FirstOrDefault(i => i.ItemType == x.ItemType && i.ItemKey == x.ItemKey && i.Kind != "extra");
            if (it is null) continue;
            if (x.Rating is int rr && (rr < 1 || rr > it.MaxRating) && it.Kind is not ("smart" or "binary")) throw Bad($"مستوى «{it.Title}» من 1 إلى {it.MaxRating}.");
            if (it.Kind == "binary" && x.Outcome is { Length: > 0 } o && it.Outcomes.All(z => z.Outcome != o)) throw Bad($"النتيجة المختارة ليست في جدول الهدف «{it.Title}».");
            // BR-YE-04: لا يُختار مستوى الهدف الذكي يدوياً؛ يُحتسب من المنجز
            var manual = it.Kind is "qual" or "standard" or "element";
            await Upsert(db, tx, rid, it.ItemType, it.ItemKey,
                "Actual = @actual, Outcome = @outcome, Evidence = @evidence, Justification = @just" + (manual ? ", Rating = CASE WHEN AdjustedBy IS NULL THEN @rating ELSE Rating END" : ""),
                new { actual = it.Kind == "smart" ? x.Actual : null, outcome = it.Kind == "binary" ? x.Outcome : null, evidence = (x.Evidence ?? "").Trim(), just = (x.Justification ?? "").Trim(), rating = x.Rating });
        }
        await db.ExecuteAsync("DELETE FROM dbo.YearendCompetencyNotes WHERE ReviewId = @rid", new { rid }, tx);
        foreach (var c in (req.Competencies ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Justification)).GroupBy(c => c.CompetencyId).Select(g => g.First()))
            await db.ExecuteAsync("INSERT INTO dbo.YearendCompetencyNotes (ReviewId, CompetencyId, Justification) VALUES (@rid, @c, @j)", new { rid, c = c.CompetencyId, j = c.Justification!.Trim() }, tx);
    }

    private static async Task<object> Snapshot(SqlConnection db, int rid, IDbTransaction? tx)
    {
        var rv = await db.QuerySingleAsync<ReviewRow>("SELECT * FROM dbo.YearendReviews WHERE Id = @rid", new { rid }, tx);
        var items = await db.QueryAsync("SELECT ItemType, ItemKey, Actual, Outcome, Evidence, Rating, Justification, OriginalRating, AdjustReason FROM dbo.YearendItems WHERE ReviewId = @rid ORDER BY Id", new { rid }, tx);
        return new { rv.State, rv.Score, rv.CalcRating, rv.Rating, rv.CapReason, rv.DevAssessment, rv.NextSteps, rv.RecommendedAction, items };
    }

    public static object View(Result res) => new
    {
        levels = res.Levels, achievements = res.Achievements, competencies = res.Competencies, elements = res.Elements,
        score = res.Score, calcRating = res.CalcRating, rating = res.Rating, capReason = res.CapReason, rated = res.Rated, total = res.Total, issues = res.Issues,
    };

    // ---------------------------------------------------------------- ما يُعرض مع نموذج السجل
    public static async Task<object?> Info(SqlConnection db, Session me, RecordRow r, Planning.Roles roles)
    {
        var phase = await PhaseOf(db, r.CycleId, null);
        if (phase is null || !r.IsIncluded || r.State != "approved") return null;
        var today = AppClock.Today.ToDateTime(TimeOnly.MinValue);
        var rv = await LoadReview(db, r.Id, null);
        var privileged = !roles.Employee && (roles.Manager || roles.NextLevel || roles.Calibrator || me.Has(Hr));
        var reviewer = await CanReview(db, me, r, roles, null);
        var state = rv?.State ?? "not_started";
        var fin = await db.QuerySingleOrDefaultAsync<FinalRow>(@"SELECT Rating, CalibratedRating, CalibReason, CalibCriterion, FinalRating, FinalApprovedAt, NotifiedAt, MeetingDate, MeetingDiffReason,
 MeetingDevSummary, MeetingAt, ResultAckAt FROM dbo.YearendReviews WHERE CycleEmployeeId = @id", new { id = r.Id });
        var rel = await Release.Load(db, r.CycleId, null);
        var notified = fin?.NotifiedAt is not null;
        // مدير المدير لا يرى المسودة قبل الرفع، والموظف لا يرى أي نتيجة قبل نشرها له بعد الاعتماد النهائي (BR-YE-07)
        var seesManager = (privileged && (roles.Manager || me.Has(Hr) || roles.Calibrator || Locked.Contains(state))) || (roles.Employee && notified);
        var insider = !roles.Employee && (me.Has(Hr) || roles.Calibrator);
        var seesFinal = insider || (privileged && rel.PublishedManagersAt is not null) || (roles.Employee && notified);
        var t = await LoadTemplate(db, r, null);
        var saved = rv is null ? new Dictionary<string, ItemState>() : await Items(db, rv.Id, null);
        var notes = rv is null ? new Dictionary<int, string>() : await CompNotes(db, rv.Id, null);
        Result? calc = null;
        if (seesManager && rv is not null)
        {
            var (cap, why) = CapFor(r);
            calc = Compute(t, saved, notes, await Extras(db, r.Id, null), await EvidenceFiles(db, rv.Id, null), cap, why);
        }
        var seesSelf = roles.Employee || (privileged && (rv?.SelfState == "submitted" || phase.SelfUntil < today));
        var adjusters = (await db.QueryAsync<(int Id, string DisplayName)>("SELECT Id, DisplayName FROM dbo.Users WHERE Id IN @ids",
            new { ids = saved.Values.Where(s => s.AdjustedBy is not null).Select(s => s.AdjustedBy!.Value).Distinct().DefaultIfEmpty(0) })).ToDictionary(x => x.Id, x => x.DisplayName);
        var fileRows = rv is null ? new List<(int Id, string Owner, string? ItemType, int? ItemKey, string FileName, int SizeBytes)>() : (await db.QueryAsync<(int Id, string Owner, string? ItemType, int? ItemKey, string FileName, int SizeBytes)>(
            "SELECT Id, Owner, ItemType, ItemKey, FileName, SizeBytes FROM dbo.YearendAttachments WHERE ReviewId = @rid ORDER BY Id", new { rid = rv.Id })).ToList();
        var files = fileRows
            .Where(f => f.Owner == "self" ? seesSelf : seesManager)
            .Select(f => new { f.Id, f.Owner, f.ItemType, f.ItemKey, f.FileName, f.SizeBytes }).ToList();
        return new
        {
            phase = new { phase.Name, phase.OpensOn, phase.ClosesOn, phase.IsOpen, selfUntil = phase.SelfUntil, started = phase.IsOpen || today >= phase.OpensOn },
            state, selfState = rv?.SelfState ?? "none", selfSubmittedAt = rv?.SelfSubmittedAt, submittedAt = rv?.SubmittedAt, approvedAt = rv?.ApprovedAt,
            selfSummary = seesSelf ? rv?.SelfSummary : null,
            items = t.Items.Select(it =>
            {
                saved.TryGetValue(Key(it.ItemType, it.ItemKey), out var s);
                return new
                {
                    it.ItemType, it.ItemKey, it.Title, it.Group, it.Kind, it.Weight, it.TargetType, it.TargetValue, it.Direction, it.Outcomes, it.CompetencyId, it.CompetencyName, it.MaxRating,
                    selfRating = seesSelf ? s?.SelfRating : null, selfNote = seesSelf ? s?.SelfNote : null,
                    actual = seesManager ? s?.Actual : null, outcome = seesManager ? s?.Outcome : null, evidence = seesManager ? s?.Evidence : null,
                    rating = seesManager ? (it.Kind is "smart" or "binary" ? calc?.Levels.GetValueOrDefault(Key(it.ItemType, it.ItemKey)) : s?.Rating) : null,
                    achievement = seesManager ? calc?.Achievements.GetValueOrDefault(Key(it.ItemType, it.ItemKey)) : null,
                    justification = seesManager ? s?.Justification : null,
                    originalRating = seesManager ? s?.OriginalRating : null,
                    adjustedBy = seesManager && s?.AdjustedBy is int ab ? adjusters.GetValueOrDefault(ab) : null,
                    adjustReason = seesManager ? s?.AdjustReason : null,
                };
            }),
            competencyNotes = seesManager ? notes : null,
            devAssessment = seesManager ? rv?.DevAssessment : null, nextSteps = seesManager ? rv?.NextSteps : null, recommendedAction = seesManager ? rv?.RecommendedAction : null,
            calc = calc is null ? null : View(calc),
            cap = seesManager && CapFor(r).Cap is int c ? new { cap = c, reason = CapFor(r).Reason } : null,
            internalOnly = seesManager && r.InternalOnly,
            sickLeaveDays = me.Has(Hr) ? r.SickLeaveDays : null,
            attachments = files,
            final = !seesFinal || fin?.FinalRating is null && !insider ? null : new
            {
                finalRating = fin?.FinalRating, preliminary = fin?.Rating, calibratedRating = fin?.CalibratedRating,
                calibReason = roles.Employee ? null : fin?.CalibReason, calibCriterion = roles.Employee ? null : fin?.CalibCriterion,
                approvedAt = fin?.FinalApprovedAt, notifiedAt = fin?.NotifiedAt, meetingDate = fin?.MeetingDate, meetingDiffReason = fin?.MeetingDiffReason,
                meetingDevSummary = fin?.MeetingDevSummary, meetingAt = fin?.MeetingAt, ackAt = fin?.ResultAckAt,
            },
            can = new
            {
                meeting = roles.Manager && rel.PublishedManagersAt is not null && fin?.FinalRating is not null,
                ackResult = roles.Employee && notified && fin?.ResultAckAt is null,
                self = roles.Employee && phase.CycleOpen && phase.IsOpen && rv?.SelfState != "submitted" && !Locked.Contains(state) && today <= phase.SelfUntil,
                edit = roles.Manager && phase.CycleOpen && phase.IsOpen && !Locked.Contains(state),
                review = reviewer && state == "awaiting_next_level",
                reopen = me.Has("specialist") && state == "approved" && fin?.FinalApprovedAt is null,
                sickLeave = me.Has("specialist"),
            },
        };
    }

    public sealed class FinalRow
    {
        public int? Rating { get; set; }
        public int? CalibratedRating { get; set; }
        public string? CalibReason { get; set; }
        public string? CalibCriterion { get; set; }
        public int? FinalRating { get; set; }
        public DateTime? FinalApprovedAt { get; set; }
        public DateTime? NotifiedAt { get; set; }
        public DateTime? MeetingDate { get; set; }
        public string? MeetingDiffReason { get; set; }
        public string? MeetingDevSummary { get; set; }
        public DateTime? MeetingAt { get; set; }
        public DateTime? ResultAckAt { get; set; }
    }

    public sealed class OverviewRow
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string FullName { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public int? ExecDeptId { get; set; }
        public int? DepartmentId { get; set; }
        public string? ManagerName { get; set; }
        public int? ManagerId { get; set; }
        public int? NextLevelId { get; set; }
        public string? LevelCode { get; set; }
        public string? SpecialCase { get; set; }
        public bool InternalOnly { get; set; }
        public bool ForcedExcluded { get; set; }
        public string State { get; set; } = "";
        public string SelfState { get; set; } = "";
        public decimal? Score { get; set; }
        public int? CalcRating { get; set; }
        public int? Rating { get; set; }
        public string? CapReason { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public int Adjusted { get; set; }
    }

    // ---------------------------------------------------------------- الإعلان والتذكيرات
    public static async Task Announce(SqlConnection db, IDbTransaction tx, int cycleId)
    {
        var c = await db.QuerySingleAsync<(string Name, DateTime? SelfUntil, DateTime OpensOn)>(
            "SELECT c.Name, s.SelfAssessmentUntil, p.OpensOn FROM dbo.Cycles c JOIN dbo.CycleSettings s ON s.CycleId = c.Id JOIN dbo.CyclePhases p ON p.CycleId = c.Id AND p.Code = 'yearend' WHERE c.Id = @cycleId",
            new { cycleId }, tx);
        var recs = await db.QueryAsync<(int Id, int EmployeeId)>("SELECT Id, EmployeeId FROM dbo.CycleEmployees WHERE CycleId = @cycleId AND IsIncluded = 1 AND [State] = 'approved'", new { cycleId }, tx);
        foreach (var x in recs)
            await Notify.Send(db, tx, "NT-01Y", x.EmployeeId, x.Id, new() { ["cycle"] = c.Name, ["due"] = (c.SelfUntil ?? c.OpensOn.AddDays(9)).ToString("yyyy-MM-dd") }, $"yeopen-{x.Id}");
    }

    /// <summary>NT-08: تقييم بانتظار مدير المدير أو مُعاد للمدير بعد أيام العمل المضبوطة بلا إجراء.</summary>
    public static async Task<int> Reminders(SqlConnection db)
    {
        var sent = 0;
        var today = AppClock.Today;
        var holidays = await WorkDays.Holidays(db);
        var rows = await db.QueryAsync<(int RecordId, string State, DateTime UpdatedAt, int Days)>(@"SELECT v.CycleEmployeeId, v.[State], v.UpdatedAt, s.ActionReminderDays FROM dbo.YearendReviews v
 JOIN dbo.CycleEmployees r ON r.Id = v.CycleEmployeeId JOIN dbo.Cycles c ON c.Id = r.CycleId JOIN dbo.CycleSettings s ON s.CycleId = c.Id
 WHERE c.[Status] = 'open' AND v.[State] IN ('awaiting_next_level', 'returned')");
        foreach (var x in rows)
        {
            var days = WorkDays.Between(DateOnly.FromDateTime(x.UpdatedAt.AddHours(3)), today, holidays);
            if (days < x.Days) continue;
            var r = await Planning.LoadRecord(db, x.RecordId);
            var vars = new Dictionary<string, string> { ["state"] = x.State == "returned" ? "مُعاد للمدير" : "بانتظار مدير المدير", ["days"] = days.ToString() };
            var dedup = $"nt08x-{x.RecordId}-{x.UpdatedAt:yyyyMMddHHmm}";
            if (x.State == "returned") await Notify.ToManager(db, null, "NT-08X", r, vars, dedup);
            else if (await NextLevelOf(db, r, null) is int nl) await Notify.Planning(db, null, "NT-08X", r, nl, vars, dedup);
            sent++;
        }
        return sent;
    }
}
