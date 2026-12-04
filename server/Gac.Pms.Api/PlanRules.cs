namespace Gac.Pms.Api;

/// <summary>
/// قواعد نموذج تخطيط الأداء (القسم 4.2). كل مخالفة تحمل رمز القاعدة في الوثيقة ونصاً يشرحها (NFR-12).
/// الحفظ مسودةً لا يُمنع؛ الإرسال والاعتماد يُمنعان بأي مخالفة مانعة.
/// </summary>
public static class PlanRules
{
    public sealed record Context(
        SettingsRow Settings, LevelRow Level, RecordRow Record, int CycleYear,
        ISet<int> ActiveQualGoals, ISet<int> ScopeKpis, ISet<int> RecordCompetencies,
        IReadOnlyDictionary<int, int> ElementCompetency, ISet<string> Methods, ISet<string> Priorities);

    public static List<Issue> Check(Context c, IReadOnlyList<GoalReq> goals, IReadOnlyList<DevItemReq> dev)
    {
        var s = c.Settings;
        var issues = new List<Issue>();
        void Add(string rule, string msg, bool blocking = true) => issues.Add(new Issue(rule, msg, blocking));

        if (!c.Level.HasGoals)
        {
            // BR-PLN-10: الوظيفة المساندة التي لا تُسقط عليها الأهداف لا ترى قسم الأهداف.
            if (goals.Count > 0) Add("BR-PLN-10", "هذه الوظيفة تُقيَّم بمعايير الأداء الأربعة، ولا تُضاف لها أهداف.");
        }
        else
        {
            var min = c.Record.NoMinGoals ? 1 : s.MinGoals;
            var max = c.Record.MaxGoals ?? s.MaxGoals;
            if (goals.Count < min || goals.Count > max)
                Add("BR-PLN-01", min == max ? $"عدد الأهداف يجب أن يكون {min}." : $"عدد الأهداف (الذكية والنوعية معاً) يجب أن يكون من {min} إلى {max}، والحالي {goals.Count}.");

            for (var i = 0; i < goals.Count; i++)
            {
                if (goals[i].Weight < s.MinGoalWeight)
                    Add("BR-PLN-02", $"وزن الهدف {i + 1} أقل من {s.MinGoalWeight:0.##}%.");
                if (goals.Count > 1 && goals[i].Weight > s.MaxGoalWeight)
                    Add("BR-PLN-02", $"وزن الهدف {i + 1} أعلى من {s.MaxGoalWeight:0.##}%.");
            }
            var total = goals.Sum(g => g.Weight);
            if (goals.Count > 0 && total != 100m)
                Add("BR-PLN-02", $"مجموع أوزان الأهداف يجب أن يكون 100% بالضبط، والحالي {total:0.##}%.");

            var quals = goals.Where(g => g.Kind == "qual").ToList();
            if (!c.Level.IsLeader && quals.Count > 0)
                Add("BR-PLN-06", "الأهداف النوعية لشاغلي الوظائف القيادية فقط.");
            if (c.Level.IsLeader && quals.Count < s.MinQualGoals && !c.Record.NoMinGoals)
                Add("BR-PLN-08", $"الحد الأدنى للأهداف النوعية للقادة {s.MinQualGoals}، والحالي {quals.Count}.");
            var dup = quals.Where(g => g.QualGoalId is not null).GroupBy(g => g.QualGoalId).Any(x => x.Count() > 1);
            if (dup) Add("BR-PLN-07", "لا يُكرَّر الهدف النوعي نفسه مرتين.");

            var yearStart = new DateTime(c.CycleYear, 1, 1);
            var yearEnd = new DateTime(c.CycleYear, 12, 31);
            for (var i = 0; i < goals.Count; i++)
            {
                var g = goals[i];
                var n = $"الهدف {i + 1}";
                if (g.Kind == "qual")
                {
                    if (g.QualGoalId is not int qid || !c.ActiveQualGoals.Contains(qid))
                        Add("BR-PLN-07", $"{n}: الهدف النوعي يُختار من البنك فقط.");
                    if (g.TargetValue is not null || !string.IsNullOrWhiteSpace(g.Formula))
                        Add("BR-PLN-07", $"{n}: الهدف النوعي لا يُطلب له مستهدف رقمي أو معادلة.");
                    continue;
                }
                if (g.Kind != "smart") { Add("BR-PLN-03", $"{n}: نوع الهدف غير معروف."); continue; }
                var text = Core.Clean(g.Text);
                // لا حد أقصى لطول نص الهدف (قرار 30 نوفمبر 2026)؛ يبقى الإعداد GoalTextMax في المخطط دون أثر.
                if (text == "") Add("BR-PLN-03", $"{n}: نص الهدف إلزامي.");
                if (g.KpiId is int k && !c.ScopeKpis.Contains(k)) Add("BR-PLN-03", $"{n}: المؤشر المرتبط ليس من مؤشرات الإدارة.");
                var binary = g.TargetType == "binary";
                if (g.TargetType is not ("pct" or "count" or "amount" or "time" or "binary")) Add("BR-PLN-03", $"{n}: اختر نوع المستهدف.");
                if (!binary && g.TargetValue is null) Add("BR-PLN-03", $"{n}: القيمة المستهدفة إلزامية.");
                if (!binary && g.Direction is not ("up" or "down" or "change")) Add("BR-PLN-03", $"{n}: اختر اتجاه المؤشر.");
                if (Core.Clean(g.Formula) == "" && !binary) Add("BR-PLN-03", $"{n}: معادلة القياس إلزامية.");
                if (Core.Clean(g.DataSource) == "") Add("BR-PLN-03", $"{n}: مصدر البيانات إلزامي.");
                if (g.StartDate is null || g.EndDate is null) Add("BR-PLN-03", $"{n}: تاريخ البداية والنهاية إلزاميان.");
                else
                {
                    if (g.StartDate < yearStart || g.EndDate > yearEnd || g.EndDate < g.StartDate)
                        Add("BR-PLN-04", $"{n}: مدة الهدف يجب أن تقع داخل سنة الدورة {c.CycleYear}.");
                    else if (!c.Record.InternalOnly && g.StartDate.Value.AddMonths(s.MinGoalMonths) > g.EndDate.Value.AddDays(1))
                        Add("BR-PLN-04", $"{n}: مدة الهدف لا تقل عن {s.MinGoalMonths} أشهر.");
                }
                // BR-CAL-03: الهدف الثنائي أو ذو المستهدف الصفري له جدول يربط النتيجة بالمستوى.
                var needsMap = binary || g.TargetValue == 0m;
                var map = g.Outcomes ?? [];
                if (needsMap && map.Count(o => Core.Clean(o.Outcome) != "") < 2)
                    Add("BR-CAL-03", $"{n}: عرّف جدولاً من نتيجتين على الأقل يربط النتيجة بالمستوى.");
                if (map.Any(o => o.Level is < 1 or > 5)) Add("BR-CAL-03", $"{n}: المستوى في جدول النتائج من 1 إلى 5.");
            }
        }

        // خطة التطوير جزء من نموذج التخطيط لكل المستويات (BR-PLN-13) بحقولها (BR-PLN-12).
        if (dev.Count == 0) Add("BR-PLN-13", "أضف بنداً واحداً على الأقل في خطة التطوير الفردية.");
        for (var i = 0; i < dev.Count; i++)
        {
            var d = dev[i];
            var n = $"بند التطوير {i + 1}";
            if (d.CompetencyId is not int cid) Add("BR-PLN-12", $"{n}: اختر الجدارة.");
            else if (d.ElementId is not int eid || !c.ElementCompetency.TryGetValue(eid, out var owner) || owner != cid)
                Add("BR-PLN-12", $"{n}: اختر عنصراً من عناصر الجدارة المختارة.");
            if (d.CurrentMastery is not (>= 1 and <= 4) || d.TargetMastery is not (>= 1 and <= 4))
                Add("BR-PLN-12", $"{n}: حدد الإتقان الحالي والمستهدف.");
            else if (d.TargetMastery < d.CurrentMastery)
                Add("BR-PLN-12", $"{n}: الإتقان المستهدف لا يقل عن الحالي.");
            if (d.Priority is null || !c.Priorities.Contains(d.Priority)) Add("BR-PLN-12", $"{n}: اختر الأولوية.");
            var goal = Core.Clean(d.DevGoal);
            if (goal == "") Add("BR-PLN-12", $"{n}: الهدف التطويري إلزامي.");
            else if (goal.Length > s.DevGoalMax) Add("BR-PLN-12", $"{n}: الهدف التطويري {goal.Length} حرفاً، والحد الأقصى {s.DevGoalMax}.");
            var methods = d.Methods ?? [];
            if (methods.Count == 0 || methods.Count > s.DevMethodsMax || methods.Any(m => !c.Methods.Contains(m)) || methods.Distinct().Count() != methods.Count)
                Add("BR-PLN-12", $"{n}: اختر من طريقة إلى {s.DevMethodsMax} طرق تطوير.");
            if (Core.Clean(d.Activity) == "") Add("BR-PLN-12", $"{n}: النشاط إلزامي.");
            if (Core.Clean(d.Measure) == "") Add("BR-PLN-12", $"{n}: مقياس الإنجاز إلزامي.");
            if (d.TargetQuarter is not (>= 1 and <= 4)) Add("BR-PLN-12", $"{n}: اختر الربع المستهدف.");
        }
        return issues;
    }

    /// <summary>تنبيه غير مانع (BR-PLN-05): نص الهدف الذكي يحسن أن يبدأ بفعل أو مصدر يدل على عمل.</summary>
    public static IEnumerable<Issue> Hints(IReadOnlyList<GoalReq> goals)
    {
        string[] starts = ["رفع", "خفض", "تقليل", "زيادة", "تحقيق", "إنجاز", "تطوير", "إطلاق", "تنفيذ", "تحسين", "أتمتة", "إعداد", "بناء", "استكمال", "تقليص", "ضمان", "نشر", "إغلاق", "تفعيل", "إصدار"];
        for (var i = 0; i < goals.Count; i++)
        {
            if (goals[i].Kind != "smart") continue;
            var first = Core.Normalize(goals[i].Text).Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (first != "" && !starts.Any(v => first.StartsWith(Core.Normalize(v))) && !first.StartsWith("ي") && !first.StartsWith("ت"))
                yield return new Issue("BR-PLN-05", $"الهدف {i + 1}: يُستحسن أن يبدأ نص الهدف بفعل يحدد العمل المطلوب.", false);
        }
    }
}
