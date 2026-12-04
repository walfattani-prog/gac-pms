using System.Net;
using System.Text.Json;
using Gac.Pms.Api;
using Xunit;

namespace Gac.Pms.Tests;

/// <summary>
/// معايير قبول المرحلة الثالثة: المراجعة نصف السنوية (AC-06، AC-07، BR-MID-01 إلى BR-MID-04)
/// ومتابعة الأداء المنخفض (BR-LOW-01، BR-LOW-03، US-35، US-36).
/// </summary>
[Collection("world")]
public sealed class Phase3Tests(World w)
{
    private static DateTime At(int month, int day) => new(2027, month, day, 6, 0, 0, DateTimeKind.Utc);

    private Task Phase(string op) => op == "open" ? w.OpenPhase("midyear") : w.Send(HttpMethod.Post, $"/api/cycles/{w.CycleId}/phases/midyear/{op}", w.Admin);

    private static bool Has(JsonElement notes, string code) => notes.EnumerateArray().Any(n => n.GetProperty("code").GetString() == code);

    private async Task<JsonElement> Notes(string no) => (await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens[no])).Body;

    private static object Body(JsonElement form, bool document, int? overall, bool complete = true) => new
    {
        document, meetingDate = "2027-06-08", gaps = complete ? "تأخر في الهدف الثاني" : "", correctivePlan = complete ? "جلسة أسبوعية حتى نهاية يوليو" : "", overallPrelim = overall,
        items = form.GetProperty("midyear").GetProperty("items").EnumerateArray().Select(i => new
        {
            itemType = i.GetProperty("itemType").GetString(), itemKey = i.GetProperty("itemKey").GetInt32(), progress = "أُنجز 40%", rating = (int?)2,
        }).ToList(),
        devUpdates = form.GetProperty("midyear").GetProperty("dev").EnumerateArray().Select(d => new
        {
            devSortOrder = d.GetProperty("devSortOrder").GetInt32(), status = "ongoing", scheduleChange = "", justification = "",
        }).ToList(),
    };

    // US-14/15/16 وBR-MID-01/02/04 وBR-LOW-01/03: التوثيق إلزامي، والتقدير 2 يفتح ملفاً سرياً يمر بالجلسة الرسمية والخطة والمتابعة
    [Fact]
    public async Task Midyear_review_opens_a_confidential_low_performance_file()
    {
        var id = await w.Approved("P6", "S1");
        try
        {
            AppClock.FixedUtc = At(6, 2);
            var form = await w.Form("S1", id);
            var (closed, _) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/midyear", w.Tokens["S1"], Body(form, true, 2));
            Assert.Equal(HttpStatusCode.BadRequest, closed);
            await Phase("open");
            Assert.True(Has(await Notes("P6"), "NT-01M"));

            // الموظف لا يوثّق، والمسودة الناقصة تُحفظ، والتوثيق الناقص يُرفض
            var (emp, _) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/midyear", w.Tokens["P6"], Body(form, false, null));
            Assert.Equal(HttpStatusCode.Forbidden, emp);
            AppClock.FixedUtc = At(6, 10);
            var (draft, db) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/midyear", w.Tokens["S1"], Body(form, false, null, false));
            Assert.True(draft == HttpStatusCode.OK, db.ToString());
            Assert.Equal("draft", db.GetProperty("state").GetString());
            var empDraft = (await w.Form("P6", id)).GetProperty("midyear");
            Assert.Equal(JsonValueKind.Null, empDraft.GetProperty("items")[0].GetProperty("progress").ValueKind); // لا يرى المسودة
            var (bad, bb) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/midyear", w.Tokens["S1"], Body(form, true, 2, false));
            Assert.Equal((HttpStatusCode)422, bad);
            Assert.Contains("BR-MID-02", bb.ToString());

            var (doc, dd) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/midyear", w.Tokens["S1"], Body(form, true, 2));
            Assert.True(doc == HttpStatusCode.OK, dd.ToString());
            Assert.Equal("documented", dd.GetProperty("state").GetString());
            Assert.True(Has(await Notes("P6"), "NT-MIDD"));
            Assert.True(Has(await Notes("S1"), "NT-07"));
            Assert.True(Has(await Notes("H1"), "NT-07"));

            // BR-MID-01 وBR-LOW-03: الموظف يرى البنود ولا يرى التقدير العام ولا الملف
            var empForm = await w.Form("P6", id);
            var m = empForm.GetProperty("midyear");
            Assert.Equal("أُنجز 40%", m.GetProperty("items")[0].GetProperty("progress").GetString());
            Assert.Equal(JsonValueKind.Null, m.GetProperty("overallPrelim").ValueKind);
            Assert.Equal(JsonValueKind.Null, m.GetProperty("lowPerf").ValueKind);
            Assert.DoesNotContain(empForm.GetProperty("log").EnumerateArray(), l => l.GetProperty("stage").GetString() == "lowperf");
            Assert.DoesNotContain((await Notes("P6")).EnumerateArray(), n => n.GetProperty("code").GetString()!.StartsWith("NT-07"));
            var mgr = (await w.Form("S1", id)).GetProperty("midyear");
            Assert.Equal(2, mgr.GetProperty("overallPrelim").GetInt32());
            var fid = mgr.GetProperty("lowPerf").GetProperty("id").GetInt32();
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Get, $"/api/lowperf/{fid}", w.Tokens["P6"])).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Get, $"/api/lowperf/{fid}", w.Tokens["O1"])).Status);
            Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Get, $"/api/lowperf/{fid}", w.Tokens["M1"])).Status);
            var (_, hrList) = await w.Send(HttpMethod.Get, $"/api/lowperf?cycleId={w.CycleId}", w.Tokens["H1"]);
            Assert.Contains(hrList.EnumerateArray(), f => f.GetProperty("id").GetInt32() == fid && f.GetProperty("state").GetString() == "open");
            var (_, p6List) = await w.Send(HttpMethod.Get, $"/api/lowperf?cycleId={w.CycleId}", w.Tokens["P6"]);
            Assert.Empty(p6List.EnumerateArray());

            // US-16: اطلاع الموظف بتعليق، ثم تُقفل المراجعة
            var (ack, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/midyear/acknowledge", w.Tokens["P6"], new { text = "سأعمل على الخطة" });
            Assert.Equal(HttpStatusCode.NoContent, ack);
            Assert.True(Has(await Notes("S1"), "NT-MIDA"));
            var (locked, _) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/midyear", w.Tokens["S1"], Body(form, true, 3));
            Assert.Equal(HttpStatusCode.BadRequest, locked);

            // الجلسة الرسمية أولاً، ثم الخطة يعتمدها مدير المدير
            var (noFormal, _) = await w.Send(HttpMethod.Put, $"/api/lowperf/{fid}/plan", w.Tokens["S1"], new { improvementAreas = "الالتزام بالمواعيد", improvementPlan = "خطة", submit = true });
            Assert.Equal(HttpStatusCode.BadRequest, noFormal);
            var (fu, _) = await w.Send(HttpMethod.Post, $"/api/lowperf/{fid}/sessions", w.Tokens["S1"], new { kind = "followup", sessionDate = "2027-06-10", notes = "متابعة", progress = "improving" });
            Assert.Equal(HttpStatusCode.BadRequest, fu);
            var (formal, fb) = await w.Send(HttpMethod.Post, $"/api/lowperf/{fid}/sessions", w.Tokens["S1"], new { kind = "formal", sessionDate = "2027-06-10", notes = "جلسة رسمية: حُددت مناطق التحسين." });
            Assert.True(formal == HttpStatusCode.NoContent, fb.ToString());
            var (sp, spb) = await w.Send(HttpMethod.Put, $"/api/lowperf/{fid}/plan", w.Tokens["S1"], new { improvementAreas = "الالتزام بالمواعيد", improvementPlan = "متابعة أسبوعية وتدريب على إدارة الوقت", submit = true });
            Assert.True(sp == HttpStatusCode.NoContent, spb.ToString());
            Assert.True(Has(await Notes("M1"), "NT-07P"));
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/lowperf/{fid}/decide", w.Tokens["S1"], new { decision = "approve" })).Status);
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/lowperf/{fid}/decide", w.Tokens["M1"], new { decision = "return", note = "" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/lowperf/{fid}/decide", w.Tokens["M1"], new { decision = "approve" })).Status);

            // NT-07: تذكير شهري إذا مضى 30 يوماً بلا جلسة
            AppClock.FixedUtc = At(7, 15);
            await w.Send(HttpMethod.Post, "/api/jobs/run", w.Admin);
            Assert.True(Has(await Notes("S1"), "NT-07M"));

            // الإغلاق بعد جلسة متابعة
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/lowperf/{fid}/close", w.Tokens["S1"], new { outcome = "improved", reason = "تحسن" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/lowperf/{fid}/sessions", w.Tokens["S1"], new { kind = "followup", sessionDate = "2027-07-15", notes = "تحسن ملحوظ", progress = "improving" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/lowperf/{fid}/close", w.Tokens["S1"], new { outcome = "improved", reason = "تحسن الالتزام بالمواعيد" })).Status);
            var (_, done) = await w.Send(HttpMethod.Get, $"/api/lowperf/{fid}", w.Tokens["H1"]);
            Assert.Equal("closed", done.GetProperty("file").GetProperty("state").GetString());
            Assert.Equal(2, done.GetProperty("sessions").GetArrayLength());
        }
        finally { AppClock.FixedUtc = World.Start; await Phase("close"); }
    }

    // AC-07 وBR-MID-03 وUS-17: زر الإخطار من 1 يوليو حتى اليوم الخامس عشر من أيام العمل، إذا لم تُوثَّق المراجعة
    [Fact]
    public async Task AC07_notice_button_window()
    {
        var id = await w.Approved("P7", "S1");
        var other = await w.RecordOf("P3");
        try
        {
            AppClock.FixedUtc = At(6, 15);
            Assert.False((await w.Form("P7", id)).GetProperty("midyear").GetProperty("can").GetProperty("notice").GetBoolean());
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/midyear/notice", w.Tokens["P7"], new { text = "" })).Status);

            AppClock.FixedUtc = At(7, 1);
            var form = await w.Form("P7", id);
            Assert.True(form.GetProperty("midyear").GetProperty("can").GetProperty("notice").GetBoolean());
            // AC-06: لا تقييم ذاتي ولا نتيجة شاملة للموظف
            Assert.Equal(JsonValueKind.Null, form.GetProperty("midyear").GetProperty("overallPrelim").ValueKind);
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/midyear/notice", w.Tokens["S1"], new { text = "" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/midyear/notice", w.Tokens["P7"], new { text = "لم يُعقد اجتماع" })).Status);
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/midyear/notice", w.Tokens["P7"], new { text = "" })).Status);
            Assert.True(Has(await Notes("S1"), "NT-06"));
            Assert.True(Has(await Notes("H1"), "NT-06"));

            // اليوم الخامس عشر من أيام العمل (21 يوليو) آخر يوم، ويختفي الزر بعده
            AppClock.FixedUtc = At(7, 21);
            Assert.True((await w.Form("P3", other)).GetProperty("midyear").GetProperty("can").GetProperty("notice").GetBoolean());
            AppClock.FixedUtc = At(7, 22);
            Assert.False((await w.Form("P3", other)).GetProperty("midyear").GetProperty("can").GetProperty("notice").GetBoolean());

            var (_, comp) = await w.Send(HttpMethod.Get, $"/api/midyear/{w.CycleId}/compliance", w.Tokens["H1"]);
            var row = comp.GetProperty("rows").EnumerateArray().First(r => r.GetProperty("id").GetInt32() == id);
            Assert.True(row.GetProperty("late").GetBoolean());
            Assert.NotEqual(JsonValueKind.Null, row.GetProperty("noticeAt").ValueKind);
        }
        finally { AppClock.FixedUtc = World.Start; }
    }
}
