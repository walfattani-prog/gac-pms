namespace Gac.Pms.Api;

/// <summary>
/// محرك الاحتساب (القسم 5): دوال خالصة بلا قاعدة بيانات، تعمل بالأرقام العشرية الدقيقة ولا تقرّب أي رقم وسيط (BR-CAL-09).
/// </summary>
public static class Calc
{
    /// <summary>BR-CAL-01: مستوى الهدف من نسبة الإنجاز بحدود متصلة (x نسبة عشرية: 1.05 = 105%).</summary>
    public static int GoalLevel(decimal x) =>
        x < 0.80m ? 1 : x < 0.95m ? 2 : x <= 1.05m ? 3 : x < 1.15m ? 4 : 5;

    /// <summary>
    /// BR-CAL-02: نسبة الإنجاز. الأعلى أفضل: المنجز ÷ المستهدف. الأقل أفضل: المستهدف ÷ المنجز.
    /// نسبة التغيير: التغيير المحقق ÷ التغيير المستهدف (يُدخلان نسبتين). يعيد null إذا لزم جدول خاص (BR-CAL-03).
    /// </summary>
    public static decimal? Achievement(string? direction, decimal? target, decimal? actual)
    {
        if (target is not decimal t || actual is not decimal a || t == 0) return null;
        return direction switch
        {
            "down" => a == 0 ? decimal.MaxValue : t / a,
            _ => a / t,
        };
    }

    /// <summary>BR-CAL-04: G = Σ(مستوى × وزن) ÷ 5، والأوزان نسب مئوية مجموعها 100.</summary>
    public static decimal Goals(IEnumerable<(int Level, decimal Weight)> goals)
    {
        var list = goals.ToList();
        var total = list.Sum(g => g.Weight);
        return total == 0 ? 0 : list.Sum(g => g.Level * g.Weight) / total / 5m;
    }

    /// <summary>BR-CAL-05: P = متوسط المعايير ÷ 5.</summary>
    public static decimal Standards(IEnumerable<int> levels)
    {
        var l = levels.ToList();
        return l.Count == 0 ? 0 : (decimal)l.Sum() / l.Count / 5m;
    }

    /// <summary>BR-CAL-06: تقييم كل جدارة متوسط عناصرها دون تقريب، وC = متوسط الجدارات ÷ 3.</summary>
    public static decimal Competency(IEnumerable<int> elements)
    {
        var e = elements.ToList();
        return e.Count == 0 ? 0 : (decimal)e.Sum() / e.Count;
    }

    public static decimal Competencies(IEnumerable<decimal> perCompetency)
    {
        var c = perCompetency.ToList();
        return c.Count == 0 ? 0 : c.Sum() / c.Count / 3m;
    }

    /// <summary>BR-CAL-07: نسبة العنصر الإضافي = الدرجة ÷ أقصى درجة.</summary>
    public static decimal Extra(decimal score, decimal max) => max == 0 ? 0 : score / max;

    /// <summary>F = Σ نسبة العنصر × وزنه (الوزن نسبة مئوية).</summary>
    public static decimal Final(IEnumerable<(decimal Ratio, decimal Weight)> elements) => elements.Sum(e => e.Ratio * e.Weight / 100m);

    /// <summary>BR-CAL-08: التقييم من F بالقيمة الدقيقة قبل أي تقريب.</summary>
    public static int Rating(decimal f) =>
        f < 0.40m ? 1 : f < 0.60m ? 2 : f < 0.80m ? 3 : f < 0.90m ? 4 : 5;

    /// <summary>BR-CAL-11: القيد بعد التحويل إلى تقييم.</summary>
    public static int Capped(int rating, int? cap) => cap is int c && rating > c ? c : rating;
}
