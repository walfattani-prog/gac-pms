namespace Gac.Pms.Api;

/// <summary>
/// التصنيف الآلي للموظف في الدورة (PR-01 الخطوة 6، BR-CFG-03، BR-LCH-01/02، القسم 6):
/// المستوى الوظيفي وملف المسمى، والحالة الخاصة، والاستثناء من التصنيف الإجباري، والاستحقاق، ومهلة التخطيط.
/// </summary>
public static class Classify
{
    public sealed record Profile(int Id, string Pattern, string LevelCode, bool IsActive);
    public sealed record Input(int EmployeeId, string JobTitle, int? GradeRank, DateTime? HireDate, string ServiceStatus, bool IsPlaceholder, int? ManagerId);

    public sealed class Result
    {
        public int EmployeeId { get; init; }
        public string? LevelCode { get; set; }
        public int? TitleProfileId { get; set; }
        public int? ManagerId { get; set; }
        public bool IsIncluded { get; set; } = true;
        public bool ForcedExcluded { get; set; }
        public string RewardEligible { get; set; } = "yes";
        public string? SpecialCase { get; set; }
        public bool InternalOnly { get; set; }
        public int? MaxGoals { get; set; }
        public bool NoMinGoals { get; set; }
        public DateOnly? PlanDueDate { get; set; }
        public bool PlanNotRequired { get; set; }
        public List<string> Notes { get; } = [];
    }

    /// <summary>أطول بادئة مطابقة لمسمى الموظف بعد توحيد الكتابة. المسمى غير المفعّل لا يُسند ويُحال للمراجعة.</summary>
    public static Profile? Match(string title, IEnumerable<Profile> profiles)
    {
        var t = Core.Normalize(title);
        if (t == "") return null;
        return profiles
            .Select(p => (p, n: Core.Normalize(p.Pattern)))
            .Where(x => x.n != "" && (t == x.n || t.StartsWith(x.n + " ")))
            .OrderByDescending(x => x.n.Length)
            .Select(x => x.p)
            .FirstOrDefault();
    }

    public static Result Run(Input e, int year, IReadOnlyList<Profile> profiles, int newHireDays, DateOnly planningCloses, ISet<DateOnly> holidays)
    {
        var r = new Result { EmployeeId = e.EmployeeId, ManagerId = e.ManagerId };
        var p = Match(e.JobTitle, profiles);
        if (p is null) r.Notes.Add("لم يُطابق المسمى أي فئة في مصفوفة الجدارات؛ يحتاج تصنيفاً يدوياً.");
        else if (!p.IsActive) r.Notes.Add($"المسمى يطابق فئة غير مفعّلة ({p.Pattern})؛ يحتاج تصنيفاً يدوياً.");
        else { r.LevelCode = p.LevelCode; r.TitleProfileId = p.Id; }

        if (e.IsPlaceholder) { r.IsIncluded = false; r.Notes.Add("حساب دور مفترض."); return r; }
        if (p is not null && Core.Normalize(p.Pattern).StartsWith(Core.Normalize("نائب الرئيس")))
        {
            // SC-14: نواب الرئيس بمسار اعتماد خاص يعتمده الرئيس التنفيذي؛ خارج التجربة ما لم يُشمَلوا يدوياً.
            r.IsIncluded = false; r.SpecialCase = "SC-14"; r.Notes.Add("مسار قيادي خاص (SC-14).");
            return r;
        }

        switch (e.ServiceStatus)
        {
            case "ended": r.IsIncluded = false; r.Notes.Add("منتهية خدمته."); return r;
            case "seconded_out":
                r.SpecialCase = "SC-09"; r.ForcedExcluded = true; r.RewardEligible = "agreement"; r.PlanNotRequired = true;
                r.Notes.Add("معار: يُدخل تقييمه من تقرير الجهة المستعيرة بلا نموذج تخطيط.");
                return r;
            case "seconded_in": r.SpecialCase = "SC-10"; r.ForcedExcluded = true; r.RewardEligible = "agreement"; break;
            case "study": r.SpecialCase = "SC-11"; r.RewardEligible = "prorata"; break;
            case "trainee": r.SpecialCase = "SC-12"; r.ForcedExcluded = true; r.RewardEligible = "no"; break;
        }

        // BR-LCH-02: المساندة من الدرجة الثالثة فما دون، والسكرتارية التنفيذية، والمتدربون — خارج التصنيف الإجباري.
        var support = r.LevelCode is "support_goals" or "support_std";
        var execSecretary = Core.Normalize(e.JobTitle).StartsWith(Core.Normalize("سكرتير تنفيذي"));
        if ((support && e.GradeRank is <= 3) || execSecretary)
        {
            r.ForcedExcluded = true;
            r.SpecialCase ??= "SC-13";
        }

        // القسم 6: التعيين خلال الدورة.
        if (e.HireDate is DateTime hd && hd.Year == year)
        {
            var hire = DateOnly.FromDateTime(hd);
            if (hire < new DateOnly(year, 7, 1))
            {
                r.SpecialCase = "SC-01";
                var due = WorkDays.Add(hire, newHireDays, holidays);
                r.PlanDueDate = due > planningCloses ? due : planningCloses;
            }
            else if (hire < new DateOnly(year, 10, 1))
            {
                r.SpecialCase = "SC-02"; r.MaxGoals = 3; r.NoMinGoals = true; r.RewardEligible = "no"; r.ForcedExcluded = true;
                r.PlanDueDate = WorkDays.Add(hire, newHireDays, holidays);
            }
            else
            {
                r.SpecialCase = "SC-03"; r.InternalOnly = true; r.NoMinGoals = true; r.RewardEligible = "no"; r.ForcedExcluded = true;
                r.PlanDueDate = WorkDays.Add(hire, newHireDays, holidays);
            }
        }
        else if (e.HireDate is DateTime later && later.Year > year)
        {
            r.IsIncluded = false; r.Notes.Add("تاريخ مباشرته بعد سنة الدورة.");
        }
        return r;
    }
}
