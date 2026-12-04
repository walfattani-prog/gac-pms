using System.Net;
using System.Text.Json;
using Xunit;

namespace Gac.Pms.Tests;

/// <summary>
/// معايير قبول المرحلة السادسة: الحالات الخاصة (PR-11: SC-04 وSC-06 وSC-08 وSC-09) والتقارير RP-01 إلى RP-14.
/// مسار التظلم (PR-09، AC-19) يُختبر في نهاية مسار الاعتماد في Phase5Tests لأنه يحتاج نتيجة نهائية مبلَّغة.
/// </summary>
[Collection("world")]
public sealed class Phase6Tests(World w)
{
    private Task<(HttpStatusCode Status, JsonElement Body)> Event(int id, object body) => w.Send(HttpMethod.Post, $"/api/planning/records/{id}/special-cases", w.Tokens["H1"], body);
    private async Task<JsonElement> Special(int id) => (await w.Form("H1", id)).GetProperty("special");
    private async Task<JsonElement[]> Tasks(string no) => (await w.Send(HttpMethod.Get, "/api/tasks", w.Tokens[no])).Body.EnumerateArray().ToArray();

    [Fact]
    public async Task Special_cases()
    {
        var z1 = await w.RecordOf("Z1");
        var z2 = await w.RecordOf("Z2");
        var z3 = await w.RecordOf("Z3");
        var z4 = await w.RecordOf("Z4");

        // المختص وحده، وبقرار مرجعي
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/planning/records/{z4}/special-cases", w.Tokens["F1"], new { code = "sick", days = 10, decisionNo = "ق/1" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Event(z4, new { code = "sick", days = 10, decisionNo = "" })).Status);

        // SC-05 ثم SC-06: مجموع الإجازات المرضية أكثر من 100 يوم
        Assert.Equal(HttpStatusCode.OK, (await Event(z4, new { code = "sick", days = 40, decisionNo = "ق/2" })).Status);
        var s4 = await Special(z4);
        Assert.Equal(40, s4.GetProperty("sickLeaveDays").GetInt32());
        Assert.Equal("SC-05", s4.GetProperty("specialCase").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Event(z4, new { code = "sick", days = 70, decisionNo = "ق/3" })).Status);
        s4 = await Special(z4);
        Assert.Equal(110, s4.GetProperty("sickLeaveDays").GetInt32());
        Assert.Equal("SC-06", s4.GetProperty("specialCase").GetString());

        // SC-08: عمل فعلي أقل من 6 أشهر ← بلا تقييم ولا استحقاق
        Assert.Equal(HttpStatusCode.OK, (await Event(z2, new { code = "SC-08", days = 250, decisionNo = "ق/4" })).Status);
        var s2 = await Special(z2);
        Assert.True(s2.GetProperty("frozen").GetBoolean());
        Assert.Equal("no", s2.GetProperty("rewardEligible").GetString());

        // SC-09: التقييم المعادل للمعار فقط
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, $"/api/planning/records/{z4}/equivalent-rating", w.Tokens["H1"], new { rating = 4, decisionNo = "تقرير" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await Event(z3, new { code = "SC-09", decisionNo = "ق/5" })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Put, $"/api/planning/records/{z3}/equivalent-rating", w.Tokens["H1"], new { rating = 4, decisionNo = "تقرير الجهة المستعيرة 2027" })).Status);

        // SC-04: ملخص إلزامي من المدير السابق ثم النقل واجتماع مراجعة الأهداف للمدير الجديد
        Assert.Equal(HttpStatusCode.BadRequest, (await Event(z1, new { code = "SC-04", decisionNo = "ق/6", newManagerNo = "F1" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await Event(z1, new { code = "SC-04", decisionNo = "ق/6", newManagerNo = "Z4" })).Status);
        var handover = (await Tasks("F1")).First(t => t.GetProperty("kind").GetString() == "handover_summary" && t.GetProperty("cycleEmployeeId").GetInt32() == z1);
        var tid = handover.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/tasks/{tid}/done", w.Tokens["Z1"], new { outcome = "x" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/tasks/{tid}/done", w.Tokens["F1"], new { outcome = "" })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/tasks/{tid}/done", w.Tokens["F1"], new { outcome = "أنجز إقفال الربع الأول ويحتاج دعماً في التقارير" })).Status);
        Assert.Contains(await Tasks("Z4"), t => t.GetProperty("kind").GetString() == "goals_review" && t.GetProperty("cycleEmployeeId").GetInt32() == z1);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Get, $"/api/planning/records/{z1}", w.Tokens["Z4"])).Status);

        var (_, log) = await w.Send(HttpMethod.Get, $"/api/special-cases/{w.CycleId}", w.Tokens["H1"]);
        Assert.True(log.GetProperty("events").GetArrayLength() >= 5);
    }

    [Fact]
    public async Task Reports()
    {
        var (_, catalog) = await w.Send(HttpMethod.Get, "/api/reports", w.Tokens["H1"]);
        Assert.Equal(14, catalog.GetArrayLength());
        foreach (var r in catalog.EnumerateArray())
        {
            var code = r.GetProperty("code").GetString();
            var (s, b) = await w.Send(HttpMethod.Get, $"/api/reports/{code}?cycleId={w.CycleId}", w.Tokens["H1"]);
            Assert.True(s == HttpStatusCode.OK, code + ": " + b);
            Assert.Equal(b.GetProperty("columns").GetArrayLength(), b.GetProperty("rows").EnumerateArray().Select(x => x.GetArrayLength()).DefaultIfEmpty(b.GetProperty("columns").GetArrayLength()).First());
        }
        // الصلاحية: الموظف لا يرى تقارير الموارد البشرية، ويرى ملفه
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Get, $"/api/reports/RP-02?cycleId={w.CycleId}", w.Tokens["Z3"])).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Get, $"/api/reports/RP-12?cycleId={w.CycleId}", w.Tokens["Z3"])).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Get, $"/api/reports/RP-13?cycleId={w.CycleId}", w.Tokens["F1"])).Status);

        var req = new HttpRequestMessage(HttpMethod.Get, $"/api/reports/RP-01?cycleId={w.CycleId}&format=xlsx");
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", w.Tokens["H1"]);
        var res = await w.Http.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var zip = new System.IO.Compression.ZipArchive(await res.Content.ReadAsStreamAsync());
        Assert.NotNull(zip.GetEntry("xl/worksheets/sheet1.xml"));
    }

    // قرار 4 ديسمبر 2026: فتح المراحل بطلب من المختص يعتمده المدير التنفيذي للموارد البشرية
    [Fact]
    public async Task Phase_opening_needs_hr_exec_approval()
    {
        var url = $"/api/cycles/{w.CycleId}/phases/checkin1/open";
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, url, w.Tokens["F1"], new { reason = "x" })).Status);
        var (s1, b1) = await w.Send(HttpMethod.Post, url, w.Tokens["H1"], new { reason = "بدء المراجعة الأولى" });
        Assert.Equal(HttpStatusCode.Accepted, s1);
        var rid = b1.GetProperty("requestId").GetInt32();
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, url, w.Tokens["H1"], new { reason = "مكرر" })).Status);
        Assert.Contains((await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["R1"])).Body.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-CYR");
        // المختص لا يعتمد، والرفض يتطلب سبباً
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/cycles/requests/{rid}/decide", w.Tokens["H1"], new { decision = "approve" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/cycles/requests/{rid}/decide", w.Tokens["R1"], new { decision = "reject", note = "" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, $"/api/cycles/requests/{rid}/decide", w.Tokens["R1"], new { decision = "reject", note = "بعد اكتمال التخطيط" })).Status);
        Assert.Contains((await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["H1"])).Body.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-CYD");

        var (s2, b2) = await w.Send(HttpMethod.Post, url, w.Tokens["H1"], new { reason = "اكتمل التخطيط" });
        Assert.Equal(HttpStatusCode.Accepted, s2);
        var (a, ab) = await w.Send(HttpMethod.Post, $"/api/cycles/requests/{b2.GetProperty("requestId").GetInt32()}/decide", w.Tokens["R1"], new { decision = "approve" });
        Assert.True(a == HttpStatusCode.OK, ab.ToString());
        var (_, list) = await w.Send(HttpMethod.Get, $"/api/cycles/{w.CycleId}/requests", w.Tokens["H1"]);
        Assert.Contains(list.EnumerateArray(), r => r.GetProperty("phaseCode").GetString() == "checkin1" && r.GetProperty("state").GetString() == "approved");
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, url, w.Tokens["H1"], new { reason = "مفتوحة" })).Status);
        await w.Send(HttpMethod.Post, $"/api/cycles/{w.CycleId}/phases/checkin1/close", w.Admin);
    }
}
