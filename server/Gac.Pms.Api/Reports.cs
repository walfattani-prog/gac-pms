using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>
/// التقارير واللوحات (القسم 8): أربعة عشر تقريراً، كل منها يُفلتر بالدورة والإدارة التنفيذية والمستوى الوظيفي، ويحترم نطاق صلاحية
/// المستخدم، ويُصدَّر إلى Excel (وإلى PDF بالطباعة من الواجهة).
/// </summary>
public static class Reports
{
    private static readonly string[] Hr = ["specialist", "hr_exec", "admin"];

    public sealed record Def(string Code, string Title, string Users, Func<Session, bool> Allowed);
    public sealed record Table(string Title, List<string> Columns, List<object?[]> Rows, List<string> Summary, List<double>? Widths = null);

    public static readonly List<Def> Catalog =
    [
        new("RP-01", "لوحة الالتزام بالمراحل", "الموارد البشرية، النواب، المدراء", _ => true),
        new("RP-02", "جودة الأهداف", "الموارد البشرية", me => me.Has(Hr)),
        new("RP-03", "سجل تغيير الأهداف", "الموارد البشرية", me => me.Has(Hr)),
        new("RP-04", "توزيع التقييمات مقابل المقاعد", "الموارد البشرية، النواب، الرئيس التنفيذي", me => me.Has([.. Hr, "deputy", "ceo"])),
        new("RP-05", "أثر المعايرة", "الموارد البشرية، الرئيس التنفيذي", me => me.Has([.. Hr, "ceo"])),
        new("RP-06", "الفجوة بين التقييم الذاتي وتقييم المدير", "الموارد البشرية", me => me.Has(Hr)),
        new("RP-07", "تحليل الجدارات", "الموارد البشرية، التدريب", me => me.Has(Hr)),
        new("RP-08", "الاحتياجات التدريبية", "الموارد البشرية، التدريب", me => me.Has(Hr)),
        new("RP-09", "الأداء المنخفض", "الموارد البشرية", me => me.Has(Hr)),
        new("RP-10", "التظلمات", "الموارد البشرية، لجنة التظلمات", me => me.Has([.. Hr, "committee"])),
        new("RP-11", "الحالات الخاصة", "الموارد البشرية", me => me.Has(Hr)),
        new("RP-12", "ملف الموظف والنتائج التاريخية", "الموظف، المدير، الموارد البشرية", _ => true),
        new("RP-13", "لوحة المدير", "المدراء", _ => true),
        new("RP-14", "النتائج النهائية للاعتماد", "الموارد البشرية", me => me.Has(Hr)),
    ];

    /// <summary>سجلات الدورة ضمن نطاق المستخدم وبالمرشحات.</summary>
    public sealed class Rec
    {
        public int Id { get; set; }
        public int EmployeeId { get; set; }
        public string EmployeeNo { get; set; } = "";
        public string FullName { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public int? ExecDeptId { get; set; }
        public string? ExecName { get; set; }
        public string? DeptName { get; set; }
        public string? LevelCode { get; set; }
        public string? LevelName { get; set; }
        public int? ManagerId { get; set; }
        public string? ManagerName { get; set; }
        public string State { get; set; } = "";
        public string? SpecialCase { get; set; }
        public string RewardEligible { get; set; } = "";
        public bool ForcedExcluded { get; set; }
        public bool InternalOnly { get; set; }
        public int? SickLeaveDays { get; set; }
        public int? WorkedDays { get; set; }
        public bool Frozen { get; set; }
        public DateTime? PlanDueDate { get; set; }
        public string? MidyearState { get; set; }
        public DateTime? NoticeAt { get; set; }
        public string? YearendState { get; set; }
        public decimal? Score { get; set; }
        public int? Rating { get; set; }
        public int? CalcRating { get; set; }
        public int? CalibratedRating { get; set; }
        public string? CalibReason { get; set; }
        public string? CalibCriterion { get; set; }
        public int? FinalRating { get; set; }
        public string? SelfState { get; set; }
    }

    private static async Task<List<Rec>> Records(SqlConnection db, Session me, int cycleId, int? execDeptId, string? levelCode, bool includeAll = false)
    {
        var rows = (await db.QueryAsync<Rec>(@"SELECT r.Id, r.EmployeeId, e.EmployeeNo, e.FullName, e.JobTitle, e.ExecDeptId, x.ShortName AS ExecName, d.Name AS DeptName, r.LevelCode, l.Name AS LevelName,
 r.ManagerId, m.FullName AS ManagerName, r.[State], r.SpecialCase, r.RewardEligible, r.ForcedExcluded, r.InternalOnly, r.SickLeaveDays, r.WorkedDays, r.Frozen, r.PlanDueDate,
 mv.[State] AS MidyearState, mn.CreatedAt AS NoticeAt, yv.[State] AS YearendState, yv.Score, yv.Rating, yv.CalcRating, yv.CalibratedRating, yv.CalibReason, yv.CalibCriterion, yv.FinalRating, yv.SelfState
 FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId LEFT JOIN dbo.ExecDepts x ON x.Id = e.ExecDeptId LEFT JOIN dbo.Departments d ON d.Id = e.DepartmentId
 LEFT JOIN dbo.JobLevels l ON l.CycleId = r.CycleId AND l.Code = r.LevelCode LEFT JOIN dbo.Employees m ON m.Id = r.ManagerId
 LEFT JOIN dbo.MidyearReviews mv ON mv.CycleEmployeeId = r.Id LEFT JOIN dbo.MidyearNotices mn ON mn.CycleEmployeeId = r.Id LEFT JOIN dbo.YearendReviews yv ON yv.CycleEmployeeId = r.Id
 WHERE r.CycleId = @cycleId AND (r.IsIncluded = 1 OR @all = 1) AND (@execDeptId IS NULL OR e.ExecDeptId = @execDeptId) AND (@levelCode IS NULL OR r.LevelCode = @levelCode)
 ORDER BY x.SortOrder, d.Name, e.FullName", new { cycleId, execDeptId, levelCode = string.IsNullOrEmpty(levelCode) ? null : levelCode, all = includeAll ? 1 : 0 })).ToList();
        var scope = await Scope(db, me);
        return rows.Where(x => scope.Contains(x.EmployeeId)).ToList();
    }

    private static string Pct(int a, int b) => b == 0 ? "—" : $"{Math.Round(100m * a / b, 1)}%";
    private static string? Dec(decimal? x) => x is decimal d ? $"{Math.Round(d * 100, 2)}%" : null;

    public static async Task<Table> Build(SqlConnection db, Session me, string code, int cycleId, int? execDeptId, string? levelCode, int? employeeId)
    {
        var states = (await db.QueryAsync<(string Stage, string Code, string Name)>("SELECT Stage, Code, Name FROM dbo.WfStates")).ToDictionary(x => x.Stage + ":" + x.Code, x => x.Name);
        string S(string stage, string? c) => c is null ? "—" : states.GetValueOrDefault(stage + ":" + c, c);
        var lists = (await db.QueryAsync<(string ListCode, string Code, string Name)>("SELECT ListCode, Code, Name FROM dbo.ListItems")).ToDictionary(x => x.ListCode + ":" + x.Code, x => x.Name);
        string L(string list, string? c) => c is null ? "" : lists.GetValueOrDefault(list + ":" + c, c);
        var today = AppClock.Today.ToDateTime(TimeOnly.MinValue);
        var phases = (await db.QueryAsync<(string Code, DateTime ClosesOn)>("SELECT Code, ClosesOn FROM dbo.CyclePhases WHERE CycleId = @cycleId", new { cycleId })).ToDictionary(x => x.Code, x => x.ClosesOn);

        switch (code)
        {
            case "RP-01":
            {
                var recs = (await Records(db, me, cycleId, execDeptId, levelCode)).Where(r => r.State != "not_required").ToList();
                bool PlanLate(Rec r) => r.State != "approved" && (r.PlanDueDate ?? phases.GetValueOrDefault("planning")) < today;
                bool MidLate(Rec r) => phases.TryGetValue("midyear", out var c) && today > c && r.MidyearState is not ("documented" or "acknowledged");
                var rows = recs.GroupBy(r => (r.ExecName ?? "القطاع", r.DeptName ?? "", r.ManagerName ?? "")).Select(g => new object?[]
                {
                    g.Key.Item1, g.Key.Item2, g.Key.Item3, g.Count(),
                    Pct(g.Count(r => r.State == "approved"), g.Count()),
                    Pct(g.Count(r => r.MidyearState is "documented" or "acknowledged"), g.Count()),
                    Pct(g.Count(r => r.YearendState == "approved"), g.Count(r => r.State == "approved")),
                    g.Count(r => r.NoticeAt is not null),
                    string.Join("، ", g.Where(r => PlanLate(r) || MidLate(r)).Select(r => r.FullName)),
                }).ToList();
                return new("لوحة الالتزام بالمراحل", ["الإدارة التنفيذية", "الإدارة", "المدير المباشر", "المشمولون", "التخطيط المعتمد", "المراجعة نصف السنوية الموثقة", "التقييم الأولي المعتمد", "إخطارات عدم المراجعة", "المتأخرون بالاسم"],
                    rows, [$"المشمولون: {recs.Count}", $"التخطيط المعتمد: {Pct(recs.Count(r => r.State == "approved"), recs.Count)}", $"المتأخرون: {recs.Count(r => PlanLate(r) || MidLate(r))}"],
                    [20, 22, 22, 10, 12, 14, 14, 12, 50]);
            }
            case "RP-02":
            {
                var recs = (await Records(db, me, cycleId, execDeptId, levelCode)).Where(r => r.State != "not_required").ToList();
                var goals = (await db.QueryAsync<(int RecordId, string Kind, decimal Weight, int? KpiId, string DataSource)>(@"SELECT g.CycleEmployeeId, g.Kind, g.Weight, g.KpiId, g.DataSource FROM dbo.Goals g
 JOIN dbo.CycleEmployees r ON r.Id = g.CycleEmployeeId WHERE r.CycleId = @cycleId", new { cycleId })).ToLookup(x => x.RecordId);
                var rows = recs.Where(r => goals[r.Id].Any()).Select(r =>
                {
                    var g = goals[r.Id].ToList();
                    var smart = g.Where(x => x.Kind == "smart").ToList();
                    return new object?[] { r.EmployeeNo, r.FullName, r.ExecName, r.LevelName, g.Count, g.Sum(x => x.Weight), g.Min(x => x.Weight), g.Max(x => x.Weight),
                        Pct(smart.Count(x => x.KpiId is not null), smart.Count), g.Count(x => x.Kind == "qual"), smart.Count(x => string.IsNullOrWhiteSpace(x.DataSource)), S("planning", r.State) };
                }).ToList();
                var all = goals.SelectMany(x => x).Where(x => recs.Any(r => r.Id == x.RecordId)).ToList();
                var allSmart = all.Where(x => x.Kind == "smart").ToList();
                return new("جودة الأهداف", ["الرقم الوظيفي", "الموظف", "الإدارة التنفيذية", "المستوى", "عدد الأهداف", "مجموع الأوزان", "أقل وزن", "أعلى وزن", "المرتبطة بمؤشر إدارة", "الأهداف النوعية", "بلا مصدر بيانات", "حالة التخطيط"],
                    rows, [$"الأهداف: {all.Count}", $"المرتبطة بمؤشر: {Pct(allSmart.Count(x => x.KpiId is not null), allSmart.Count)}", $"بلا مصدر بيانات: {allSmart.Count(x => string.IsNullOrWhiteSpace(x.DataSource))}"]);
            }
            case "RP-03":
            {
                var rows = await Changes.ListRows(db, me, cycleId, null);
                return new("سجل تغيير الأهداف", ["رقم الطلب", "الموظف", "الإدارة التنفيذية", "المدير المباشر", "رافع الطلب", "تاريخ الرفع", "الحالة", "الأسباب", "صاحب القرار", "أيام العمل حتى القرار"],
                    rows.Select(x => new object?[] { x.Id, x.EmployeeName, x.ExecDeptName, x.ManagerName, x.RequestedByName, x.SubmittedAt.AddHours(3), S("change", x.State), x.Reason, x.DecidedByName, x.WorkDaysOpen }).ToList(),
                    [$"الطلبات: {rows.Count}", $"المعتمدة: {rows.Count(x => x.State == "approved")}", $"متوسط زمن القرار: {(rows.Any(x => x.DecidedAt is not null) ? rows.Where(x => x.DecidedAt is not null).Average(x => x.WorkDaysOpen).ToString("0.0") : "—")} يوم عمل"]);
            }
            case "RP-04":
            {
                var members = await Calibration.Members(db, cycleId, null);
                var model = await db.QuerySingleAsync<Calibration.Model>("SELECT Max5Pct, Max4Pct, Max12Pct, ModelJustification AS Justification, ModelState AS State FROM dbo.CycleSettings WHERE CycleId = @cycleId", new { cycleId });
                var units = await db.QueryAsync<(int Id, string Name, string State, int Extra4, int Extra5)>("SELECT Id, Name, [State], Extra4, Extra5 FROM dbo.CalUnits WHERE CycleId = @cycleId ORDER BY Id", new { cycleId });
                var rows = new List<object?[]>();
                foreach (var u in units)
                {
                    var ms = members.Where(m => m.UnitId == u.Id && m.Counted).ToList();
                    var seats = Calibration.SeatsFor(members.Where(m => m.UnitId == u.Id).ToList(), model, u.Extra4, u.Extra5);
                    string D(Func<Calibration.Member, int?> f) => string.Join(" | ", Enumerable.Range(1, 5).Select(l => $"{l}:{ms.Count(m => f(m) == l)}"));
                    var final5 = ms.Count(m => (m.FinalRating ?? m.Effective) == 5);
                    var final4 = ms.Count(m => (m.FinalRating ?? m.Effective) == 4);
                    rows.Add([u.Name, S("calunit", u.State), seats.N, D(m => m.Rating), D(m => m.FinalRating ?? m.Effective), $"{final5} / {seats.Seats5}", $"{final4} / {seats.Seats4}",
                        final5 > seats.Seats5 || final4 > seats.Seats4 ? "تجاوز" : ""]);
                }
                return new("توزيع التقييمات مقابل المقاعد", ["الوحدة", "الحالة", "العدد المرجعي", "التوزيع الأولي", "التوزيع النهائي", "(5) مقابل المقاعد", "(4) مقابل المقاعد", "تنبيه"], rows,
                    [$"النموذج: (5) {model.Max5Pct}% · (4) {model.Max4Pct}% · (1-2) {model.Max12Pct}%"], [26, 14, 12, 30, 30, 14, 14, 10]);
            }
            case "RP-05":
            {
                var recs = (await Records(db, me, cycleId, execDeptId, levelCode)).Where(r => r.CalibratedRating is not null).ToList();
                return new("أثر المعايرة", ["الرقم الوظيفي", "الموظف", "الإدارة التنفيذية", "التقييم الأولي", "بعد المعايرة", "الاتجاه", "السبب", "المعيار"],
                    recs.Select(r => new object?[] { r.EmployeeNo, r.FullName, r.ExecName, r.Rating, r.CalibratedRating, r.CalibratedRating > r.Rating ? "رفع" : "خفض", r.CalibReason, L("tiebreak", r.CalibCriterion) }).ToList(),
                    [$"تغيّر تقييم {recs.Count}: رُفع {recs.Count(r => r.CalibratedRating > r.Rating)} وخُفض {recs.Count(r => r.CalibratedRating < r.Rating)}"]);
            }
            case "RP-06":
            {
                var recs = (await Records(db, me, cycleId, execDeptId, levelCode)).Where(r => r.SelfState == "submitted").ToList();
                var items = (await db.QueryAsync<(int RecordId, int SelfRating, int Rating)>(@"SELECT v.CycleEmployeeId, i.SelfRating, i.Rating FROM dbo.YearendItems i JOIN dbo.YearendReviews v ON v.Id = i.ReviewId
 JOIN dbo.CycleEmployees r ON r.Id = v.CycleEmployeeId WHERE r.CycleId = @cycleId AND i.SelfRating IS NOT NULL AND i.Rating IS NOT NULL", new { cycleId })).ToLookup(x => x.RecordId);
                var data = recs.Select(r => (r, list: items[r.Id].ToList())).Where(x => x.list.Count > 0)
                    .Select(x => (x.r, avg: x.list.Average(i => (decimal)(i.Rating - i.SelfRating)), abs: x.list.Average(i => (decimal)Math.Abs(i.Rating - i.SelfRating)), n: x.list.Count)).ToList();
                var repeated = data.GroupBy(x => x.r.ManagerName).Where(g => g.Count() >= 2 && g.Average(x => x.abs) >= 1).Select(g => g.Key).ToHashSet();
                return new("الفجوة بين التقييم الذاتي وتقييم المدير", ["الرقم الوظيفي", "الموظف", "المدير المباشر", "البنود", "متوسط الفرق (المدير − الذاتي)", "متوسط الفرق المطلق", "مدير بفجوات متكررة"],
                    data.Select(x => new object?[] { x.r.EmployeeNo, x.r.FullName, x.r.ManagerName, x.n, Math.Round(x.avg, 2), Math.Round(x.abs, 2), repeated.Contains(x.r.ManagerName) ? "نعم" : "" }).ToList(),
                    [$"المدراء ذوو الفجوات المتكررة: {(repeated.Count == 0 ? "لا أحد" : string.Join("، ", repeated))}"]);
            }
            case "RP-07":
            {
                var ids = (await Records(db, me, cycleId, execDeptId, levelCode)).ToDictionary(r => r.Id);
                var items = (await db.QueryAsync<(int RecordId, string Competency, string Element, int Rating)>(@"SELECT v.CycleEmployeeId, c.Name, el.Name, i.Rating FROM dbo.YearendItems i
 JOIN dbo.YearendReviews v ON v.Id = i.ReviewId JOIN dbo.CycleEmployees r ON r.Id = v.CycleEmployeeId JOIN dbo.CompetencyElements el ON el.Id = i.ItemKey JOIN dbo.Competencies c ON c.Id = el.CompetencyId
 WHERE r.CycleId = @cycleId AND i.ItemType = 'element' AND i.Rating IS NOT NULL", new { cycleId })).Where(x => ids.ContainsKey(x.RecordId)).ToList();
                var rows = items.GroupBy(x => (x.Competency, x.Element, ids[x.RecordId].LevelName ?? "", ids[x.RecordId].ExecName ?? ""))
                    .Select(g => new object?[] { g.Key.Competency, g.Key.Element, g.Key.Item3, g.Key.Item4, Math.Round(g.Average(x => (decimal)x.Rating), 2), g.Count() })
                    .OrderBy(r => (decimal)r[4]!).ToList();
                var weakest = items.GroupBy(x => x.Element).OrderBy(g => g.Average(x => x.Rating)).Take(3).Select(g => $"{g.Key} ({g.Average(x => x.Rating):0.00})");
                return new("تحليل الجدارات", ["الجدارة", "العنصر", "المستوى", "الإدارة التنفيذية", "المتوسط من 3", "عدد التقييمات"], rows, [$"أكثر العناصر ضعفاً: {string.Join("، ", weakest)}"]);
            }
            case "RP-08":
            {
                var ids = (await Records(db, me, cycleId, execDeptId, levelCode)).Select(r => r.Id).ToHashSet();
                var dev = (await db.QueryAsync<(int RecordId, int SortOrder, string? Competency, string Methods, string? Priority, int? Quarter)>(@"SELECT d.CycleEmployeeId, d.SortOrder, c.Name, d.Methods, d.Priority, d.TargetQuarter
 FROM dbo.DevPlanItems d JOIN dbo.CycleEmployees r ON r.Id = d.CycleEmployeeId LEFT JOIN dbo.Competencies c ON c.Id = d.CompetencyId WHERE r.CycleId = @cycleId", new { cycleId })).Where(x => ids.Contains(x.RecordId)).ToList();
                var done = (await db.QueryAsync<(int RecordId, int DevSortOrder)>(@"SELECT v.CycleEmployeeId, u.DevSortOrder FROM dbo.MidyearDevUpdates u JOIN dbo.MidyearReviews v ON v.Id = u.ReviewId WHERE u.[Status] = 'done'"))
                    .Select(x => (x.RecordId, x.DevSortOrder)).ToHashSet();
                var flat = dev.SelectMany(d => d.Methods.Split(',', StringSplitOptions.RemoveEmptyEntries).DefaultIfEmpty("").Select(m => (d, m))).ToList();
                var rows = flat.GroupBy(x => (x.d.Competency ?? "—", x.m, x.d.Priority ?? "", x.d.Quarter))
                    .Select(g => new object?[] { g.Key.Item1, L("dev_method", g.Key.m), L("dev_priority", g.Key.Item3), g.Key.Quarter is int q ? $"الربع {q}" : "", g.Select(x => x.d.RecordId).Distinct().Count(),
                        Pct(g.Count(x => done.Contains((x.d.RecordId, x.d.SortOrder))), g.Count()) }).OrderByDescending(r => (int)r[4]!).ToList();
                return new("الاحتياجات التدريبية", ["الجدارة", "طريقة التطوير", "الأولوية", "الربع المستهدف", "عدد الموظفين", "نسبة الإنجاز"], rows,
                    [$"بنود التطوير: {dev.Count}", $"المنجزة حتى المراجعة نصف السنوية: {Pct(dev.Count(d => done.Contains((d.RecordId, d.SortOrder))), dev.Count)}"]);
            }
            case "RP-09":
            {
                var ids = (await Records(db, me, cycleId, execDeptId, levelCode)).ToDictionary(r => r.Id);
                var files = (await db.QueryAsync<LowRow>(@"SELECT f.Id, f.CycleEmployeeId, f.[Trigger], f.TriggerRating, f.[State], f.Escalated, f.PriorRating, f.[Action], f.OpenedAt,
 (SELECT MAX(s.SessionDate) FROM dbo.LowPerfSessions s WHERE s.FileId = f.Id) AS LastSession FROM dbo.LowPerfFiles f JOIN dbo.CycleEmployees r ON r.Id = f.CycleEmployeeId WHERE r.CycleId = @cycleId", new { cycleId }))
                    .Where(f => ids.ContainsKey(f.CycleEmployeeId)).ToList();
                return new("الأداء المنخفض", ["الملف", "الموظف", "الإدارة التنفيذية", "المحفز", "الحالة", "متكرر لسنتين", "الإجراء", "آخر جلسة"],
                    files.Select(f => new object?[] { f.Id, ids[f.CycleEmployeeId].FullName, ids[f.CycleEmployeeId].ExecName, $"{(f.Trigger == "midyear" ? "نصف سنوي" : "نهائي")} {f.TriggerRating}", S("lowperf", f.State),
                        f.Escalated ? $"نعم (السابق {f.PriorRating})" : "", L("esc_action", f.Action), f.LastSession }).ToList(),
                    [$"المفتوحة: {files.Count(f => f.State != "closed")}", $"المتكررة: {files.Count(f => f.Escalated)}", $"بإجراء متخذ: {files.Count(f => f.Action is not null)}"]);
            }
            case "RP-10":
            {
                var ids = (await Records(db, me, cycleId, execDeptId, levelCode, true)).ToDictionary(r => r.Id);
                var list = (await db.QueryAsync<GrvRow>(@"SELECT g.Id, g.CycleEmployeeId, g.[State], g.OriginalRating, g.SubmittedAt, g.Recommendation, g.DecidedRating, v.NotifiedAt,
 (SELECT STRING_AGG(i.ItemType, ',') FROM dbo.GrievanceItems i WHERE i.GrievanceId = g.Id) AS ItemTypes
 FROM dbo.Grievances g JOIN dbo.CycleEmployees r ON r.Id = g.CycleEmployeeId JOIN dbo.YearendReviews v ON v.CycleEmployeeId = r.Id WHERE r.CycleId = @cycleId", new { cycleId }))
                    .Where(g => ids.ContainsKey(g.CycleEmployeeId) || me.Has("committee")).ToList();
                var holidays = await WorkDays.Holidays(db);
                var decided = list.Where(g => g.State is "accepted" or "rejected").ToList();
                var names = (await db.QueryAsync<(int Id, string FullName, string? ExecName)>(@"SELECT r.Id, e.FullName, x.ShortName FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId
 LEFT JOIN dbo.ExecDepts x ON x.Id = e.ExecDeptId WHERE r.CycleId = @cycleId", new { cycleId })).ToDictionary(x => x.Id);
                return new("التظلمات", ["الطلب", "الموظف", "الإدارة التنفيذية", "العناصر", "الحالة", "النتيجة قبل", "القرار", "تاريخ التقديم", "أيام المهلة المتبقية للتقديم"],
                    list.Select(g => new object?[] { g.Id, names[g.CycleEmployeeId].FullName, names[g.CycleEmployeeId].ExecName,
                        string.Join("، ", (g.ItemTypes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Distinct().Select(t => t == "goal" ? "أهداف" : t == "standard" ? "معايير" : "جدارات")),
                        S("grievance", g.State), g.OriginalRating, g.DecidedRating, g.SubmittedAt.AddHours(3),
                        g.NotifiedAt is DateTime n ? (int?)Math.Max(0, WorkDays.Between(AppClock.Today, WorkDays.Add(DateOnly.FromDateTime(n.AddHours(3)), Grievance.WindowWorkDays, holidays), holidays)) : null }).ToList(),
                    [$"الطلبات: {list.Count}", $"المبتوت فيها: {decided.Count}", $"نسبة القبول: {Pct(decided.Count(g => g.State == "accepted"), decided.Count)}"]);
            }
            case "RP-11":
            {
                var recs = (await Records(db, me, cycleId, execDeptId, levelCode, true)).Where(r => r.SpecialCase is not null || r.SickLeaveDays is not null || r.Frozen).ToList();
                var labels = new Dictionary<string, string> { ["yes"] = "يستحق", ["no"] = "لا يستحق", ["prorata"] = "نسبي", ["agreement"] = "حسب الاتفاق" };
                return new("الحالات الخاصة", ["الرقم الوظيفي", "الموظف", "الإدارة التنفيذية", "الحالة", "الاستحقاق", "خارج التصنيف الإجباري", "تقييم داخلي", "أيام الإجازة المرضية", "أيام العمل الفعلية", "بلا تقييم"],
                    recs.Select(r => new object?[] { r.EmployeeNo, r.FullName, r.ExecName, r.SpecialCase, labels.GetValueOrDefault(r.RewardEligible, r.RewardEligible), r.ForcedExcluded ? "نعم" : "", r.InternalOnly ? "نعم" : "",
                        r.SickLeaveDays, r.WorkedDays, r.Frozen ? "نعم" : "" }).ToList(),
                    recs.GroupBy(r => r.SpecialCase ?? "—").Select(g => $"{g.Key}: {g.Count()}").ToList());
            }
            case "RP-12":
            {
                var scope = await Scope(db, me);
                var who = employeeId is int e && (scope.Contains(e) || e == me.EmployeeId) ? e : me.EmployeeId ?? 0;
                var hist = await db.QueryAsync<(int Year, int? Prelim, decimal? Score, int? Final, string Source)>(@"SELECT c.[Year], v.Rating, v.Score, v.FinalRating, N'النظام' FROM dbo.CycleEmployees r
 JOIN dbo.Cycles c ON c.Id = r.CycleId LEFT JOIN dbo.YearendReviews v ON v.CycleEmployeeId = r.Id
 WHERE r.EmployeeId = @who AND (v.NotifiedAt IS NOT NULL OR @insider = 1)
 UNION ALL SELECT [Year], NULL, NULL, FinalRating, Source FROM dbo.PriorResults WHERE EmployeeId = @who ORDER BY 1 DESC",
                    new { who, insider = who != me.EmployeeId ? 1 : 0 });
                var emp = await db.QuerySingleOrDefaultAsync<(string FullName, string EmployeeNo, string JobTitle)>("SELECT FullName, EmployeeNo, JobTitle FROM dbo.Employees WHERE Id = @who", new { who });
                return new($"ملف الموظف: {emp.FullName}", ["السنة", "التقييم الأولي", "النتيجة F", "النتيجة النهائية", "المصدر"],
                    hist.Select(h => new object?[] { h.Year, h.Prelim, Dec(h.Score), h.Final, h.Source }).ToList(), [$"{emp.EmployeeNo} · {emp.JobTitle}", "نموذج التخطيط والتقييم الكامل: افتح النموذج واطبعه PDF."]);
            }
            case "RP-13":
            {
                var acting = await ActingFor(db, me);
                var recs = (await Records(db, me, cycleId, null, null)).Where(r => r.ManagerId is int m && acting.Contains(m)).ToList();
                var tasks = (await db.QueryAsync<(int RecordId, string Title, DateTime? DueDate)>("SELECT CycleEmployeeId, Title, DueDate FROM dbo.ManagerTasks WHERE DoneAt IS NULL AND AssigneeId IN @acting",
                    new { acting = acting.DefaultIfEmpty(0) })).ToLookup(x => x.RecordId);
                var next = phases.Where(p => p.Value >= today).OrderBy(p => p.Value).Select(p => $"{p.Key}: {p.Value:yyyy-MM-dd}").FirstOrDefault();
                return new("لوحة المدير", ["الموظف", "المسمى", "التخطيط", "المراجعة نصف السنوية", "تقييم نهاية العام", "المهام المعلقة"],
                    recs.Select(r => new object?[] { r.FullName, r.JobTitle, S("planning", r.State), S("midyear", r.MidyearState ?? "not_started"), S("yearend", r.YearendState ?? "not_started"),
                        string.Join("؛ ", tasks[r.Id].Select(t => t.Title + (t.DueDate is DateTime d ? $" ({d:yyyy-MM-dd})" : ""))) }).ToList(),
                    [$"الموظفون: {recs.Count}", $"المهام المعلقة: {recs.Sum(r => tasks[r.Id].Count())}", $"أقرب موعد: {next ?? "—"}"]);
            }
            case "RP-14":
            {
                var recs = (await Records(db, me, cycleId, execDeptId, levelCode, true)).Where(r => r.FinalRating is not null || r.Rating is not null && r.YearendState == "approved").ToList();
                var rewards = (await db.QueryAsync<(int Rating, decimal BonusPct, decimal RaisePct)>("SELECT Rating, BonusPct, RaisePct FROM dbo.ReleaseRewards WHERE CycleId = @cycleId", new { cycleId })).ToDictionary(x => x.Rating);
                var labels = new Dictionary<string, string> { ["yes"] = "يستحق", ["no"] = "لا يستحق", ["prorata"] = "نسبي", ["agreement"] = "حسب الاتفاق" };
                int? Final(Rec r) => r.FinalRating ?? r.CalibratedRating ?? r.Rating;
                return new("النتائج النهائية للاعتماد", ["الرقم الوظيفي", "الموظف", "الإدارة التنفيذية", "المستوى", "التقييم الأولي", "بعد المعايرة", "النتيجة النهائية", "الاستحقاق", "المكافأة %", "العلاوة %"],
                    recs.Select(r => new object?[] { r.EmployeeNo, r.FullName, r.ExecName, r.LevelName, r.Rating, r.CalibratedRating, Final(r), labels.GetValueOrDefault(r.RewardEligible, r.RewardEligible),
                        Final(r) is int f && rewards.TryGetValue(f, out var w) ? (decimal?)w.BonusPct : null, Final(r) is int f2 && rewards.TryGetValue(f2, out var w2) ? (decimal?)w2.RaisePct : null }).ToList(),
                    Enumerable.Range(1, 5).Select(l => $"التقييم {l}: {recs.Count(r => Final(r) == l)}").ToList());
            }
            default: throw NotFound("التقرير غير معروف.");
        }
    }

    public sealed class LowRow
    {
        public int Id { get; set; }
        public int CycleEmployeeId { get; set; }
        public string Trigger { get; set; } = "";
        public int TriggerRating { get; set; }
        public string State { get; set; } = "";
        public bool Escalated { get; set; }
        public int? PriorRating { get; set; }
        public string? Action { get; set; }
        public DateTime OpenedAt { get; set; }
        public DateTime? LastSession { get; set; }
    }

    public sealed class GrvRow
    {
        public int Id { get; set; }
        public int CycleEmployeeId { get; set; }
        public string State { get; set; } = "";
        public int OriginalRating { get; set; }
        public DateTime SubmittedAt { get; set; }
        public string? Recommendation { get; set; }
        public int? DecidedRating { get; set; }
        public DateTime? NotifiedAt { get; set; }
        public string? ItemTypes { get; set; }
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/reports", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            return Results.Ok(Catalog.Select(d => new { d.Code, d.Title, d.Users, allowed = d.Allowed(me) }));
        });

        api.MapGet("/reports/levels/{cycleId:int}", async (HttpContext ctx, int cycleId) =>
        {
            await using var db = await Open();
            await Me(ctx, db);
            return Results.Ok(await db.QueryAsync("SELECT Code, Name FROM dbo.JobLevels WHERE CycleId = @cycleId ORDER BY SortOrder", new { cycleId }));
        });

        api.MapGet("/reports/{code}", async (HttpContext ctx, string code, int cycleId, int? execDeptId, string? levelCode, int? employeeId, string? format) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var def = Catalog.FirstOrDefault(d => d.Code == code) ?? throw NotFound("التقرير غير معروف.");
            if (!def.Allowed(me)) throw Forbidden("هذا التقرير خارج صلاحيتك.");
            var t = await Build(db, me, code, cycleId, execDeptId, levelCode, employeeId);
            if (format == "xlsx")
            {
                var bytes = Xlsx.Write(t.Title, t.Columns, t.Rows.Select(r => (IReadOnlyList<object?>)r), t.Widths);
                return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{code}.xlsx");
            }
            return Results.Ok(new { code, t.Title, t.Columns, t.Rows, t.Summary, generatedAt = AppClock.UtcNow });
        });
    }
}
