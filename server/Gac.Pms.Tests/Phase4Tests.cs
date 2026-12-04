using System.Net;
using System.Text.Json;
using Gac.Pms.Api;
using Xunit;

namespace Gac.Pms.Tests;

/// <summary>
/// معايير قبول المرحلة الرابعة: تقييم نهاية العام (BR-YE-01 إلى BR-YE-07، AC-13، AC-14) وقيود الحالات الخاصة (AC-18).
/// أمثلة الاحتساب نفسها في CalcTests.
/// </summary>
[Collection("world")]
public sealed class Phase4Tests(World w)
{
    private static DateTime At(int month, int day) => new(2027, month, day, 6, 0, 0, DateTimeKind.Utc);
    private Task Phase(string op) => op == "open" ? w.OpenPhase("yearend") : w.Send(HttpMethod.Post, $"/api/cycles/{w.CycleId}/phases/yearend/{op}", w.Admin);
    private async Task<JsonElement> Notes(string no) => (await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens[no])).Body;
    private static bool Has(JsonElement notes, string code) => notes.EnumerateArray().Any(n => n.GetProperty("code").GetString() == code);

    /// <summary>طلب تقييم من قالب النموذج: المنجز لكل هدف ذكي، ومستوى كل عنصر جدارة.</summary>
    private static object Body(JsonElement form, bool submit, Func<int, decimal> actual, int element, string? goalJustification, string action = "training")
    {
        var items = form.GetProperty("yearend").GetProperty("items").EnumerateArray().Select(i =>
        {
            var type = i.GetProperty("itemType").GetString()!;
            var key = i.GetProperty("itemKey").GetInt32();
            return type == "goal"
                ? new { itemType = type, itemKey = key, actual = (decimal?)actual(key), outcome = (string?)null, evidence = "تقرير نظام المهام", rating = (int?)null, justification = goalJustification ?? "" }
                : new { itemType = type, itemKey = key, actual = (decimal?)null, outcome = (string?)null, evidence = "", rating = (int?)element, justification = "" };
        }).ToList();
        return new { submit, items, competencies = Array.Empty<object>(), devAssessment = "أنجز بنود التطوير", nextSteps = "برنامج قيادي", recommendedAction = action };
    }

    [Fact]
    public async Task Yearend_flow_AC13_AC14_next_level_review()
    {
        var id = await w.Approved("Y1", "S1");
        try
        {
            AppClock.FixedUtc = At(12, 2);
            await Phase("open");
            Assert.True(Has(await Notes("Y1"), "NT-01Y"));

            // التقييم الذاتي اختياري ولا يدخل في الاحتساب (BR-YE-01)
            var empForm = await w.Form("Y1", id);
            var selfItems = empForm.GetProperty("yearend").GetProperty("items").EnumerateArray()
                .Select(i => new { itemType = i.GetProperty("itemType").GetString(), itemKey = i.GetProperty("itemKey").GetInt32(), selfRating = 1, selfNote = "إنجازي" }).ToList();
            var (sf, sfb) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/yearend/self", w.Tokens["Y1"], new { submit = true, summary = "سنة جيدة", items = selfItems });
            Assert.True(sf == HttpStatusCode.OK, sfb.ToString());
            Assert.True(Has(await Notes("S1"), "NT-SELF"));

            var form = await w.Form("S1", id);
            Assert.Equal(1, form.GetProperty("yearend").GetProperty("items")[0].GetProperty("selfRating").GetInt32());
            // الهدف الأول 110% ← مستوى 4 يتطلب مبرراً؛ والبقية 100% ← 3؛ والعناصر 2
            decimal Actual(int k) => k == 1 ? 99m : 90m;
            var (noJust, nj) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/yearend", w.Tokens["S1"], Body(form, true, Actual, 2, null));
            Assert.Equal((HttpStatusCode)422, noJust); // AC-13
            Assert.Contains("BR-YE-03", nj.ToString());

            // الاحتساب اللحظي: G = 3.25 ÷ 5، C = 2 ÷ 3، F = 65.67% ← 3
            var (pv, pb) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/yearend/preview", w.Tokens["S1"], Body(form, false, Actual, 2, "تجاوز المستهدف بتحسين الأتمتة"));
            Assert.Equal(HttpStatusCode.OK, pv);
            Assert.Equal(65.67m, Math.Round(pb.GetProperty("score").GetDecimal() * 100, 2));
            Assert.Equal(3, pb.GetProperty("rating").GetInt32());
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/yearend/preview", w.Tokens["Y1"], Body(form, false, Actual, 2, null))).Status);

            var (sub, sb) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/yearend", w.Tokens["S1"], Body(form, true, Actual, 2, "تجاوز المستهدف بتحسين الأتمتة"));
            Assert.True(sub == HttpStatusCode.OK, sb.ToString());
            Assert.Equal("awaiting_next_level", sb.GetProperty("state").GetString());
            Assert.True(Has(await Notes("M1"), "NT-08"));

            // AC-14 وBR-YE-07: لا يرى الموظف أي نتيجة في أي شاشة أو إشعار
            var hidden = (await w.Form("Y1", id)).GetProperty("yearend");
            Assert.Equal(JsonValueKind.Null, hidden.GetProperty("calc").ValueKind);
            Assert.All(hidden.GetProperty("items").EnumerateArray(), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("rating").ValueKind));
            Assert.DoesNotContain((await Notes("Y1")).EnumerateArray(), n => n.GetProperty("code").GetString()!.StartsWith("NT-08"));
            var (_, ownView) = await w.Send(HttpMethod.Get, $"/api/yearend/{w.CycleId}/overview?view=next", w.Tokens["Y1"]);
            Assert.Empty(ownView.GetProperty("rows").EnumerateArray());

            // US-21: مدير المدير يرى التقييمات مرتبة مع التوزيع، ويعدّل على مستوى البند بسبب (BR-YE-06)
            var (_, team) = await w.Send(HttpMethod.Get, $"/api/yearend/{w.CycleId}/overview?view=next", w.Tokens["M1"]);
            Assert.Contains(team.GetProperty("rows").EnumerateArray(), x => x.GetProperty("id").GetInt32() == id && x.GetProperty("rating").GetInt32() == 3);
            Assert.Equal(5, team.GetProperty("distribution").GetArrayLength());
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/yearend", w.Tokens["S1"], Body(form, false, Actual, 2, "x"))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/yearend/approve", w.Tokens["S1"])).Status);
            var (adj0, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/yearend/adjust", w.Tokens["M1"], new { itemType = "goal", itemKey = 2, rating = 4, reason = "" });
            Assert.Equal(HttpStatusCode.BadRequest, adj0);
            var (adj, ab) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/yearend/adjust", w.Tokens["M1"], new { itemType = "goal", itemKey = 2, rating = 4, reason = "أثر الهدف الثاني على مؤشر الإدارة" });
            Assert.True(adj == HttpStatusCode.OK, ab.ToString());
            Assert.Equal(68.67m, Math.Round(ab.GetProperty("score").GetDecimal() * 100, 2)); // G = 3.5 ÷ 5
            Assert.True(Has(await Notes("S1"), "NT-08A"));
            var mgrView = (await w.Form("S1", id)).GetProperty("yearend").GetProperty("items").EnumerateArray().First(i => i.GetProperty("itemType").GetString() == "goal" && i.GetProperty("itemKey").GetInt32() == 2);
            Assert.Equal(3, mgrView.GetProperty("originalRating").GetInt32());
            Assert.Equal(4, mgrView.GetProperty("rating").GetInt32());
            Assert.Equal("أثر الهدف الثاني على مؤشر الإدارة", mgrView.GetProperty("adjustReason").GetString());

            // الإعادة بسبب، ثم الرفع مجدداً، ثم الاعتماد
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/yearend/return", w.Tokens["M1"], new { reason = "" })).Status);
            Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/yearend/return", w.Tokens["M1"], new { reason = "وضّح أدلة الهدف الأول" })).Status);
            Assert.True(Has(await Notes("S1"), "NT-08R"));
            var (re, rb) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/yearend", w.Tokens["S1"], Body(form, true, Actual, 2, "تجاوز المستهدف بتحسين الأتمتة، والتقرير مرفق في النظام"));
            Assert.True(re == HttpStatusCode.OK, rb.ToString());
            var (ap, apb) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/yearend/approve", w.Tokens["M1"]);
            Assert.True(ap == HttpStatusCode.OK, apb.ToString());
            Assert.Equal("approved", apb.GetProperty("state").GetString());
            Assert.True(Has(await Notes("S1"), "NT-08P"));
            Assert.Equal(JsonValueKind.Null, (await w.Form("Y1", id)).GetProperty("yearend").GetProperty("calc").ValueKind);
        }
        finally { AppClock.FixedUtc = World.Start; await Phase("close"); }
    }

    // AC-18 وBR-CAL-11: إجازات مرضية 110 أيام وF = 86.67% ← التقييم النهائي 2، ويظهر «4 قبل القيد» للموارد البشرية
    // وBR-YE-01: غياب التقييم الذاتي لا يعطّل الرفع بعد موعده
    [Fact]
    public async Task AC18_sick_leave_cap_and_self_assessment_deadline()
    {
        var id = await w.Approved("Y2", "S1");
        try
        {
            AppClock.FixedUtc = At(12, 2);
            await Phase("open");
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/sick-leave", w.Tokens["S1"], new { days = 110, reason = "قرار" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/sick-leave", w.Tokens["H1"], new { days = 110, reason = "بيان نظام الإجازات" })).Status);

            var form = await w.Form("S1", id);
            var body = Body(form, true, _ => 104m, 2, "إنجاز استثنائي موثق");   // 115.6% ← 5 لكل هدف
            var (early, eb) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/yearend", w.Tokens["S1"], body);
            Assert.Equal((HttpStatusCode)422, early);
            Assert.Contains("BR-YE-01", eb.ToString());

            AppClock.FixedUtc = At(12, 12);
            var (sub, sb) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/yearend", w.Tokens["S1"], body);
            Assert.True(sub == HttpStatusCode.OK, sb.ToString());
            var calc = sb.GetProperty("calc");
            Assert.Equal(86.67m, Math.Round(calc.GetProperty("score").GetDecimal() * 100, 2));
            Assert.Equal(4, calc.GetProperty("calcRating").GetInt32());
            Assert.Equal(2, calc.GetProperty("rating").GetInt32());
            Assert.Contains("SC-06", calc.GetProperty("capReason").GetString());

            var (_, hr) = await w.Send(HttpMethod.Get, $"/api/yearend/{w.CycleId}/overview", w.Tokens["H1"]);
            var row = hr.GetProperty("rows").EnumerateArray().First(x => x.GetProperty("id").GetInt32() == id);
            Assert.Equal(4, row.GetProperty("calcRating").GetInt32());
            Assert.Equal(2, row.GetProperty("rating").GetInt32());
        }
        finally { AppClock.FixedUtc = World.Start; await Phase("close"); }
    }
}
