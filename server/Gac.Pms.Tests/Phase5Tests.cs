using System.Net;
using System.Text.Json;
using Gac.Pms.Api;
using Xunit;

namespace Gac.Pms.Tests;

/// <summary>
/// معايير قبول المرحلة الخامسة: المعايرة (AC-15، AC-16، AC-17، BR-CAB-01 إلى BR-CAB-07) واعتماد النتائج وإبلاغها
/// (US-27 إلى US-30، BR-REL-01 إلى BR-REL-04) وتصعيد الأداء المنخفض (AC-20، BR-LOW-02).
/// </summary>
[Collection("world")]
public sealed class Phase5Tests(World w)
{
    private static DateTime At(int month, int day) => new(2027, month, day, 6, 0, 0, DateTimeKind.Utc);
    private async Task<JsonElement> Notes(string no) => (await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens[no])).Body;
    private static bool Has(JsonElement notes, string code) => notes.EnumerateArray().Any(n => n.GetProperty("code").GetString() == code);

    private async Task<int> ApprovedPlan(string no)
    {
        var id = await w.RecordOf(no);
        var form = await w.Form(no, id);
        var hasGoals = form.GetProperty("level").GetProperty("hasGoals").GetBoolean();
        var goals = hasGoals ? new[] { World.Smart(1, 25), World.Smart(2, 25), World.Smart(3, 25), World.Smart(4, 25) } : Array.Empty<object>();
        var (s, b) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens[no], new { goals, devPlan = new[] { World.Dev(form) }, submit = true });
        Assert.True(s == HttpStatusCode.OK, no + ": " + b);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/approve", w.Tokens["K1"])).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/consent", w.Tokens[no])).Status);
        return id;
    }

    /// <summary>تقييم كامل: الأهداف بمنجز يعطي المستوى المطلوب، والمعايير والعناصر بمستوى واحد، والمبررات كلها.</summary>
    private async Task Evaluate(string no, int id, decimal actual, int standard, int element)
    {
        var form = await w.Form("K1", id);
        var items = form.GetProperty("yearend").GetProperty("items").EnumerateArray().Select(i =>
        {
            var type = i.GetProperty("itemType").GetString()!;
            return new
            {
                itemType = type, itemKey = i.GetProperty("itemKey").GetInt32(), actual = type == "goal" ? (decimal?)actual : null, outcome = (string?)null,
                evidence = type == "goal" ? "تقرير الإدارة" : "", rating = type == "standard" ? (int?)standard : type == "element" ? element : null, justification = "موثق في تقرير الإدارة",
            };
        }).ToList();
        var comps = form.GetProperty("yearend").GetProperty("items").EnumerateArray().Where(i => i.GetProperty("itemType").GetString() == "element")
            .Select(i => i.GetProperty("competencyId").GetInt32()).Distinct().Select(c => new { competencyId = c, justification = "سلوك ملحوظ وموثق" }).ToList();
        var (s, b) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/yearend", w.Tokens["K1"],
            new { submit = true, items, competencies = comps, devAssessment = "أنجز خطته", nextSteps = "برنامج تطويري", recommendedAction = "training" });
        Assert.True(s == HttpStatusCode.OK, no + ": " + b);
        var (a, ab) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/yearend/approve", w.Tokens["D1"]);
        Assert.True(a == HttpStatusCode.OK, no + ": " + ab);
    }

    [Fact]
    public async Task Calibration_release_and_escalation()
    {
        var ids = new Dictionary<string, int>();
        for (var i = 2; i <= 13; i++) ids[$"K{i}"] = await ApprovedPlan($"K{i}");
        var (_, users) = await w.Send(HttpMethod.Get, "/api/users", w.Admin);
        int UserOf(string email) => users.EnumerateArray().First(u => u.GetProperty("email").GetString() == email).GetProperty("id").GetInt32();
        var d1 = UserOf("d1@test.gac");
        var h1 = UserOf("h1@test.gac");
        try
        {
            AppClock.FixedUtc = At(12, 12);
            await w.Send(HttpMethod.Post, $"/api/cycles/{w.CycleId}/phases/yearend/open", w.Admin);
            foreach (var k in new[] { "K2", "K3", "K4" }) await Evaluate(k, ids[k], 104, 5, 3);   // 5
            foreach (var k in new[] { "K5", "K6" }) await Evaluate(k, ids[k], 104, 5, 2);         // 4
            for (var i = 7; i <= 12; i++) await Evaluate($"K{i}", ids[$"K{i}"], 90, 3, 2);       // 3
            await Evaluate("K13", ids["K13"], 0, 5, 3);                                          // سكرتير تنفيذي: 5

            // US-22: النموذج يعدّه المختص ويوصي به النائب ويعتمده الرئيس التنفيذي
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, $"/api/calibration/{w.CycleId}/model", w.Tokens["H1"], new { max5Pct = 20, max4Pct = 35, max12Pct = 10, justification = "" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Put, $"/api/calibration/{w.CycleId}/model", w.Tokens["H1"], new { max5Pct = 20, max4Pct = 35, max12Pct = 10, justification = "أداء مؤسسي 92%، والميزانية المعتمدة، ودوران 6%" })).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/calibration/{w.CycleId}/model/approve", w.Tokens["D1"])).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/calibration/{w.CycleId}/model/recommend", w.Tokens["D1"])).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/calibration/{w.CycleId}/model/approve", w.Tokens["C1"])).Status);

            // US-23 وAC-15: وحدة أقل من 10 لا تبدأ معايرتها
            var (_, small) = await w.Send(HttpMethod.Post, $"/api/calibration/{w.CycleId}/units", w.Tokens["H1"], new { name = "وحدة صغيرة", keys = new[] { "exec:5" } });
            var smallId = small.GetProperty("id").GetInt32();
            await w.Send(HttpMethod.Put, $"/api/calibration/units/{smallId}/team", w.Tokens["D1"], new { members = new[] { new { userId = d1, role = "chair" }, new { userId = h1, role = "hr" } } });
            var (ss, sb) = await w.Send(HttpMethod.Post, $"/api/calibration/units/{smallId}/start", w.Tokens["D1"]);
            Assert.Equal(HttpStatusCode.BadRequest, ss);
            Assert.Contains("BR-CAB-03", sb.GetProperty("message").GetString());
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Delete, $"/api/calibration/units/{smallId}", w.Tokens["H1"])).Status);

            var (_, unit) = await w.Send(HttpMethod.Post, $"/api/calibration/{w.CycleId}/units", w.Tokens["H1"], new { name = "الخدمات المساندة", keys = new[] { "exec:4" } });
            var uid = unit.GetProperty("id").GetInt32();
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, $"/api/calibration/units/{uid}/team", w.Tokens["D1"], new { members = new[] { new { userId = d1, role = "chair" } } })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Put, $"/api/calibration/units/{uid}/team", w.Tokens["D1"], new { members = new[] { new { userId = d1, role = "chair" }, new { userId = h1, role = "hr" } } })).Status);
            var (st, stb) = await w.Send(HttpMethod.Post, $"/api/calibration/units/{uid}/start", w.Tokens["D1"]);
            Assert.True(st == HttpStatusCode.NoContent, stb.ToString());
            Assert.True(Has(await Notes("D1"), "NT-09"));

            // BR-CAB-04 وAC-17: 11 مشمولاً ← مقاعد (5) = 2 و(4) = 3، والسكرتير التنفيذي بتقييم 5 لا يُحتسب
            var (_, u1) = await w.Send(HttpMethod.Get, $"/api/calibration/units/{uid}", w.Tokens["D1"]);
            var seats = u1.GetProperty("seats");
            Assert.Equal(11, seats.GetProperty("n").GetInt32());
            Assert.Equal(2, seats.GetProperty("seats5").GetInt32());
            Assert.Equal(3, seats.GetProperty("seats4").GetInt32());
            Assert.Equal(3, seats.GetProperty("used5").GetInt32());
            var sec = u1.GetProperty("members").EnumerateArray().First(m => m.GetProperty("id").GetInt32() == ids["K13"]);
            Assert.False(sec.GetProperty("counted").GetBoolean());
            Assert.Equal(5, sec.GetProperty("effective").GetInt32());

            // AC-16: لا تُغلق وهي تتجاوز مقاعد (5)
            var (c1, cb1) = await w.Send(HttpMethod.Post, $"/api/calibration/units/{uid}/close", w.Tokens["D1"], new { attendees = new[] { d1, h1 } });
            Assert.Equal((HttpStatusCode)422, c1);
            Assert.Contains("BR-CAB-05", cb1.ToString());

            // BR-CAB-06: التعديل على التقييم النهائي بسبب ومعيار، ويبقى الأولي
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/calibration/units/{uid}/rate", w.Tokens["D1"], new { recordId = ids["K4"], rating = 4, reason = "مفاضلة" })).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/calibration/units/{uid}/rate", w.Tokens["K2"], new { recordId = ids["K4"], rating = 4, reason = "x", criterion = "commitment" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/calibration/units/{uid}/rate", w.Tokens["D1"], new { recordId = ids["K4"], rating = 4, reason = "أقل إسهاماً نوعياً من زميليه", criterion = "contributions" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/calibration/units/{uid}/rate", w.Tokens["D1"], new { recordId = ids["K7"], rating = 1, reason = "تكرار التأخر في المهام الحرجة", criterion = "commitment" })).Status);
            var calForm = (await w.Form("D1", ids["K4"])).GetProperty("yearend");
            Assert.Equal(4, calForm.GetProperty("final").GetProperty("calibratedRating").GetInt32());
            Assert.Equal(5, calForm.GetProperty("final").GetProperty("preliminary").GetInt32());

            var (c2, cb2) = await w.Send(HttpMethod.Post, $"/api/calibration/units/{uid}/close", w.Tokens["D1"], new { attendees = new[] { d1, h1 }, notes = "اكتمل النصاب" });
            Assert.True(c2 == HttpStatusCode.OK, cb2.ToString());
            Assert.Equal(2, cb2.GetProperty("changes").GetArrayLength()); // BR-CAB-07

            // AC-20: تقييم 2 في الدورة السابقة (مستورد)
            Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, "/api/prior-results", w.Tokens["H1"], new { source = "نتائج 2026", rows = new[] { new { employeeNo = "K7", year = 2026, rating = 2 } } })).Status);

            // US-27: التوصية ثم الاعتماد، فتُقفل النتائج ويُفتح الملف ويُصعَّد
            AppClock.FixedUtc = At(12, 20);
            var rewards = Enumerable.Range(1, 5).Select(r => new { rating = r, bonusPct = r >= 3 ? r * 5m : 0m, raisePct = r >= 3 ? r : 0m }).ToArray();
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Put, $"/api/release/{w.CycleId}/rewards", w.Tokens["H1"], new { rewards })).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/release/{w.CycleId}/approve", w.Tokens["D1"])).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/release/{w.CycleId}/recommend", w.Tokens["D1"], new { reason = "توصية القطاع" })).Status);
            var (ap, apb) = await w.Send(HttpMethod.Post, $"/api/release/{w.CycleId}/approve", w.Tokens["C1"]);
            Assert.True(ap == HttpStatusCode.OK, apb.ToString());
            Assert.Equal(1, apb.GetProperty("escalated").GetInt32());
            Assert.True(Has(await Notes("D1"), "NT-LPE"));
            var (_, files) = await w.Send(HttpMethod.Get, $"/api/lowperf?cycleId={w.CycleId}", w.Tokens["H1"]);
            var file = files.EnumerateArray().First(f => f.GetProperty("cycleEmployeeId").GetInt32() == ids["K7"]);
            Assert.True(file.GetProperty("escalated").GetBoolean());
            var fid = file.GetProperty("id").GetInt32();
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/lowperf/{fid}/action", w.Tokens["K1"], new { action = "another_chance", note = "x" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/lowperf/{fid}/action", w.Tokens["D1"], new { action = "another_chance", note = "خطة ستة أشهر بقرار النائب" })).Status);

            // BR-REL-03: النتائج مقفلة
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/planning/records/{ids["K4"]}/yearend/reopen", w.Tokens["H1"], new { reason = "مراجعة" })).Status);
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/calibration/units/{uid}/reopen", w.Tokens["H1"], new { reason = "مراجعة" })).Status);

            // US-28: النشر للمدراء أولاً، ثم للموظفين ويبدأ عدّ مهلة التظلم
            Assert.Equal(JsonValueKind.Null, (await w.Form("K4", ids["K4"])).GetProperty("yearend").GetProperty("final").ValueKind);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/release/{w.CycleId}/publish-managers", w.Tokens["H1"])).Status);
            Assert.True(Has(await Notes("K1"), "NT-RELM"));
            Assert.Equal(4, (await w.Form("K1", ids["K4"])).GetProperty("yearend").GetProperty("final").GetProperty("finalRating").GetInt32());
            Assert.Equal(JsonValueKind.Null, (await w.Form("K4", ids["K4"])).GetProperty("yearend").GetProperty("final").ValueKind);
            var (pe, peb) = await w.Send(HttpMethod.Put, $"/api/release/{w.CycleId}/employees-date", w.Tokens["H1"], new { date = (string?)null });
            Assert.True(pe == HttpStatusCode.OK, peb.ToString());
            Assert.True(Has(await Notes("K4"), "NT-REL"));
            var empView = (await w.Form("K4", ids["K4"])).GetProperty("yearend").GetProperty("final");
            Assert.Equal(4, empView.GetProperty("finalRating").GetInt32());
            Assert.NotEqual(JsonValueKind.Null, empView.GetProperty("notifiedAt").ValueKind);
            Assert.Equal(JsonValueKind.Null, empView.GetProperty("calibReason").ValueKind);

            // US-29 وUS-30: اجتماع النتيجة بسبب الفرق، واطلاع الموظف
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, $"/api/planning/records/{ids["K4"]}/result-meeting", w.Tokens["K1"], new { meetingDate = "2027-12-20", diffReason = "", devSummary = "برنامج قيادي" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Put, $"/api/planning/records/{ids["K4"]}/result-meeting", w.Tokens["K1"], new { meetingDate = "2027-12-20", diffReason = "المعايرة بمعيار الإسهامات النوعية", devSummary = "برنامج قيادي" })).Status);
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/planning/records/{ids["K4"]}/result/acknowledge", w.Tokens["K4"])).Status);

            // BR-REL-04: ملف الرواتب
            var req = new HttpRequestMessage(HttpMethod.Get, $"/api/release/{w.CycleId}/payroll");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", w.Tokens["H1"]);
            var res = await w.Http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            using var zip = new System.IO.Compression.ZipArchive(await res.Content.ReadAsStreamAsync());
            using var sheet = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            var xml = await sheet.ReadToEndAsync();
            Assert.Contains(">K4<", xml);
            Assert.Contains("نسبة التناسب", xml);

            await Grievances(ids, UserOf);
        }
        finally { AppClock.FixedUtc = World.Start; await w.Send(HttpMethod.Post, $"/api/cycles/{w.CycleId}/phases/yearend/close", w.Admin); }
    }

    /// <summary>المرحلة السادسة — التظلم (PR-09): AC-19 وBR-GRV-01 وBR-GRV-02 وBR-ROL-04 ومحضر اللجنة وتصحيح الرواتب.</summary>
    private async Task Grievances(Dictionary<string, int> ids, Func<string, int> userOf)
    {
        // AC-19: اليوم الحادي والثلاثون من الإبلاغ لا يُتاح فيه التظلم
        AppClock.FixedUtc = At(12, 20).AddDays(70);
        var late = await w.Form("K5", ids["K5"]);
        Assert.False(late.GetProperty("grievance").GetProperty("available").GetBoolean());
        var goal = late.GetProperty("grievance").GetProperty("choices").EnumerateArray().First(c => c.GetProperty("itemType").GetString() == "goal");
        object Item(JsonElement c, string example) => new { itemType = c.GetProperty("itemType").GetString(), itemKey = c.GetProperty("itemKey").GetInt32(), justification = "المنجز الفعلي أعلى مما احتُسب", example };
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, $"/api/planning/records/{ids["K5"]}/grievance", w.Tokens["K5"], new { items = new[] { Item(goal, "تقرير الربع الرابع") }, declaration = true })).Status);

        AppClock.FixedUtc = At(12, 21);
        var form = await w.Form("K4", ids["K4"]);
        Assert.True(form.GetProperty("grievance").GetProperty("available").GetBoolean());
        var c4 = form.GetProperty("grievance").GetProperty("choices").EnumerateArray().First(c => c.GetProperty("itemType").GetString() == "goal");
        // BR-GRV-02: بلا دليل ولا مثال لا يُرسل، ولا بلا إقرار
        Assert.Equal((HttpStatusCode)422, (await w.Send(HttpMethod.Put, $"/api/planning/records/{ids["K4"]}/grievance", w.Tokens["K4"], new { items = new[] { Item(c4, "") }, declaration = true })).Status);
        Assert.Equal((HttpStatusCode)422, (await w.Send(HttpMethod.Put, $"/api/planning/records/{ids["K4"]}/grievance", w.Tokens["K4"], new { items = new[] { Item(c4, "تقرير الربع الرابع") }, declaration = false })).Status);
        var (gs, gb) = await w.Send(HttpMethod.Put, $"/api/planning/records/{ids["K4"]}/grievance", w.Tokens["K4"], new { items = new[] { Item(c4, "تقرير الربع الرابع") }, declaration = true });
        Assert.True(gs == HttpStatusCode.OK, gb.ToString());
        var gid = gb.GetProperty("id").GetInt32();
        // BR-GRV-01: طلب واحد في الدورة
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, $"/api/planning/records/{ids["K4"]}/grievance", w.Tokens["K4"], new { items = new[] { Item(c4, "مثال آخر") }, declaration = true })).Status);

        // اللجنة: رئيس وأمين وعضو هو مدير مدير الموظف (يُستبعد بالتعارض — BR-ROL-04)
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Put, $"/api/grievances/{w.CycleId}/committee", w.Tokens["H1"], new { members = new[] { new { userId = userOf("y1@test.gac"), role = "chair" } } })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Put, $"/api/grievances/{w.CycleId}/committee", w.Tokens["H1"], new
        {
            members = new[] { new { userId = userOf("y1@test.gac"), role = "chair" }, new { userId = userOf("y2@test.gac"), role = "secretary" }, new { userId = userOf("d1@test.gac"), role = "member" } },
        })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Get, $"/api/grievances/item/{gid}", w.Tokens["Y1"])).Status); // لم يُحَل بعد
        Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/grievances/item/{gid}/check", w.Tokens["H1"], new { decision = "refer", note = "" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Get, $"/api/grievances/item/{gid}", w.Tokens["Y1"])).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Get, $"/api/grievances/item/{gid}", w.Tokens["D1"])).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Get, $"/api/grievances/item/{gid}", w.Tokens["K1"])).Status);

        Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/grievances/item/{gid}/notes", w.Tokens["Y2"], new { kind = "interview", date = "2027-12-22", text = "مقابلة الموظف واطلاع على التقرير" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/grievances/item/{gid}/recommend", w.Tokens["Y1"], new { recommendation = "accept", proposedRating = 4, view = "ثبت الخطأ" })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/grievances/item/{gid}/recommend", w.Tokens["Y1"], new { recommendation = "accept", proposedRating = 5, view = "ثبت خطأ صريح في احتساب الهدف الأول" })).Status);
        var (ms, mb) = await w.Send(HttpMethod.Post, $"/api/grievances/{w.CycleId}/minutes", w.Tokens["Y2"]);
        Assert.True(ms == HttpStatusCode.OK, mb.ToString());
        var mid = mb.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/grievances/minutes/{mid}/approve", w.Tokens["H1"])).Status);
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, $"/api/grievances/minutes/{mid}/approve", w.Tokens["C1"])).Status);

        // US-34: النتيجة النهائية تُحدَّث ويُبلَّغ الموظف ومديره، ويظهر التصحيح في ملف الرواتب
        Assert.Equal(5, (await w.Form("K1", ids["K4"])).GetProperty("yearend").GetProperty("final").GetProperty("finalRating").GetInt32());
        Assert.True(Has(await Notes("K4"), "NT-GRVD"));
        Assert.True(Has(await Notes("K1"), "NT-GRVD"));
        Assert.Equal("accepted", (await w.Form("K4", ids["K4"])).GetProperty("grievance").GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Get, $"/api/reports/RP-10?cycleId={w.CycleId}", w.Tokens["H1"])).Status);
        var req = new HttpRequestMessage(HttpMethod.Get, $"/api/release/{w.CycleId}/payroll-corrections");
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", w.Tokens["H1"]);
        Assert.Equal(HttpStatusCode.OK, (await w.Http.SendAsync(req)).StatusCode);
    }
}
