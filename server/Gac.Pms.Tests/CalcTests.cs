using Gac.Pms.Api;
using Xunit;

namespace Gac.Pms.Tests;

/// <summary>أمثلة القسم 5.4 ومعايير القبول AC-08 إلى AC-11: تطابق حتى منزلتين عشريتين، ولا تقريب قبل المقارنة.</summary>
public sealed class CalcTests
{
    private static decimal Pct(decimal f) => Math.Round(f * 100m, 2);

    // AC-08 والأمثلة 5 إلى 7
    [Theory]
    [InlineData("1.05", 3)]
    [InlineData("1.0501", 4)]
    [InlineData("0.9499", 2)]
    [InlineData("1.15", 5)]
    [InlineData("0.7999", 1)]
    [InlineData("0.80", 2)]
    [InlineData("0.95", 3)]
    [InlineData("1.1499", 4)]
    public void AC08_goal_level_bands(string x, int level) => Assert.Equal(level, Calc.GoalLevel(decimal.Parse(x)));

    [Fact]
    public void Achievement_by_direction()
    {
        Assert.Equal(0.9m, Calc.Achievement("up", 100, 90));
        Assert.Equal(1.25m, Calc.Achievement("down", 10, 8));      // الأقل أفضل: المستهدف ÷ المنجز
        Assert.Equal(0.9m, Calc.Achievement("change", 20, 18));    // خفض 18% من مستهدف 20%
        Assert.Null(Calc.Achievement("up", 0, 5));                 // المستهدف صفر ← جدول خاص (BR-CAL-03)
    }

    // المثال 1: احترافي 60/40، كل الأهداف 3، كل العناصر 2 ← 62.67% ← 3
    [Fact]
    public void Example1_professional()
    {
        var g = Calc.Goals([(3, 25), (3, 25), (3, 25), (3, 25)]);
        var c = Calc.Competencies(Enumerable.Repeat(Calc.Competency([2, 2, 2]), 5));
        var f = Calc.Final([(g, 60), (c, 40)]);
        Assert.Equal(62.67m, Pct(f));
        Assert.Equal(3, Calc.Rating(f));
    }

    // المثال 2: مدير 70/30، كل الأهداف 4، كل العناصر 2 ← 76.00% ← 3 (BR-CAL-10)
    [Fact]
    public void Example2_manager()
    {
        var g = Calc.Goals([(4, 20), (4, 20), (4, 20), (4, 20), (4, 20)]);
        var c = Calc.Competencies(Enumerable.Repeat(Calc.Competency([2, 2]), 7));
        var f = Calc.Final([(g, 70), (c, 30)]);
        Assert.Equal(76.00m, Pct(f));
        Assert.Equal(3, Calc.Rating(f));
    }

    // المثال 3 وAC-09: مشرف بأهداف 30/30/20/20 بمستويات 5/4/4/3، وجدارات 2.5، 2.25، 2، 3، 2.67، 2 (منها القيادة بالتأثير) ← C = 0.8009، F = 81.24% ← 4
    [Fact]
    public void Example3_AC09_supervisor()
    {
        var g = Calc.Goals([(5, 30), (4, 30), (4, 20), (3, 20)]);
        Assert.Equal(4.1m / 5m, g);
        var comps = new[]
        {
            Calc.Competency([3, 2]),          // 2.5
            Calc.Competency([3, 2, 2, 2]),    // 2.25
            Calc.Competency([2, 2, 2]),       // 2
            Calc.Competency([3, 3, 3]),       // 3
            Calc.Competency([3, 3, 2]),       // 2.666…
            Calc.Competency([2, 2]),          // 2 — القيادة بالتأثير
        };
        var c = Calc.Competencies(comps);
        Assert.Equal(0.8009m, Math.Round(c, 4));
        var f = Calc.Final([(g, 60), (c, 40)]);
        Assert.Equal(81.24m, Pct(f));
        Assert.Equal(4, Calc.Rating(f));
    }

    // المثال 4: مساندة بالمعايير 50/50، معايير 4، 4، 3، 5، وثلاث جدارات 2، 2، 3 ← 78.89% ← 3
    [Fact]
    public void Example4_support_standards()
    {
        var p = Calc.Standards([4, 4, 3, 5]);
        var c = Calc.Competencies([Calc.Competency([2]), Calc.Competency([2]), Calc.Competency([3])]);
        var f = Calc.Final([(p, 50), (c, 50)]);
        Assert.Equal(78.89m, Pct(f));
        Assert.Equal(3, Calc.Rating(f));
    }

    // AC-10: مدير بتسع جدارات ← متوسطها العام دون فصل الأساسية عن القيادية
    [Fact]
    public void AC10_all_assigned_competencies_count_equally()
    {
        var nine = new[] { 3m, 3m, 3m, 3m, 3m, 2m, 2m, 2m, 2m };
        Assert.Equal(nine.Average() / 3m, Calc.Competencies(nine));
    }

    // المثال 8: F = 79.999% ← 3 لا 4؛ والحدود الأخرى
    [Theory]
    [InlineData("0.79999", 3)]
    [InlineData("0.80", 4)]
    [InlineData("0.39999", 1)]
    [InlineData("0.40", 2)]
    [InlineData("0.5999", 2)]
    [InlineData("0.8999", 4)]
    [InlineData("0.90", 5)]
    public void Example8_final_bands(string f, int rating) => Assert.Equal(rating, Calc.Rating(decimal.Parse(f)));

    [Fact]
    public void Extra_element_and_cap()
    {
        Assert.Equal(0.8m, Calc.Extra(4, 5));
        Assert.Equal(2, Calc.Capped(4, 2));   // SC-06
        Assert.Equal(1, Calc.Capped(1, 2));
        Assert.Equal(5, Calc.Capped(5, null));
    }
}
