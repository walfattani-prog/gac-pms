using System.Net;
using System.Text.Json;
using Gac.Pms.Api;
using Xunit;

namespace Gac.Pms.Tests;

/// <summary>
/// معايير قبول المرحلة الثانية: تغيير الأهداف (AC-05، BR-CHG-01 إلى BR-CHG-04) والمراجعات الدورية (BR-CHK-01، US-09)،
/// وأن نص الهدف بلا حد أقصى لطوله.
/// </summary>
[Collection("world")]
public sealed class Phase2Tests(World w)
{
    private static object[] Changed(string first, decimal w1 = 25, decimal w4 = 25) =>
    [
        new
        {
            kind = "smart", text = first, targetType = "pct", targetValue = 95, direction = "up", formula = "المنجز ÷ المستهدف", dataSource = "نظام المهام",
            startDate = "2027-01-01", endDate = "2027-12-31", weight = w1,
        },
        World.Smart(2, 25), World.Smart(3, 25), World.Smart(4, w4),
    ];

    private static DateTime At(int month, int day) => new(2027, month, day, 6, 0, 0, DateTimeKind.Utc);

    private async Task<string> GoalText(string no, int id) =>
        (await w.Form(no, id)).GetProperty("goals")[0].GetProperty("text").GetString()!;

    // AC-05 (الشق الأول) وBR-CHG-01: تعديل في 20 مارس ينفذ مباشرة ويُبلَّغ الموظف ويحفظ إصداراً جديداً
    // ثم BR-CHG-03: بعد فتح تقييم نهاية العام لا يُقبل طلب إلا باستثناء من الموارد البشرية
    [Fact]
    public async Task AC05_direct_change_in_first_quarter_then_yearend_lock()
    {
        var id = await w.Approved("P4", "S1");
        try
        {
            AppClock.FixedUtc = At(3, 20);
            var form = await w.Form("S1", id);
            Assert.Equal("direct", form.GetProperty("change").GetProperty("mode").GetString());
            Assert.True(form.GetProperty("change").GetProperty("canChange").GetBoolean());

            // الموظف يرفع طلباً لمديره (لا يغيّر مباشرة)، ومدير المدير لا يغيّر الأهداف
            var (e1, eb) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["P4"], new { goals = Changed("هدف معدل"), reason = "سبب" });
            Assert.True(e1 == HttpStatusCode.OK, eb.ToString());
            Assert.Equal("employee", eb.GetProperty("mode").GetString());
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Post, $"/api/changes/{eb.GetProperty("requestId").GetInt32()}/withdraw", w.Tokens["P4"])).Status);
            var (e2, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["M1"], new { goals = Changed("هدف معدل"), reason = "سبب" });
            Assert.Equal(HttpStatusCode.Forbidden, e2);

            // السبب إلزامي، والقواعد كاملة (BR-CHG-03): وزن 10% يُرفض
            var (r1, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["S1"], new { goals = Changed("هدف معدل"), reason = "" });
            Assert.Equal(HttpStatusCode.BadRequest, r1);
            var (r2, b2) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["S1"], new { goals = Changed("هدف معدل", 10, 40), reason = "سبب" });
            Assert.Equal((HttpStatusCode)422, r2);
            Assert.Contains("BR-PLN-02", b2.ToString());
            // لا تغيير ← رفض
            var (r3, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["S1"], new { goals = new[] { World.Smart(1, 25), World.Smart(2, 25), World.Smart(3, 25), World.Smart(4, 25) }, reason = "سبب" });
            Assert.Equal(HttpStatusCode.BadRequest, r3);

            // نص طويل بلا حد أقصى (قرار 30 نوفمبر)
            var longText = "رفع نسبة رضا المستفيدين عن خدمات الدعم الفني " + string.Concat(Enumerable.Repeat("مع توثيق كل طلب وإغلاقه في وقته المحدد ", 12));
            Assert.True(longText.Length > 300);
            var (ok, ob) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["S1"], new { goals = Changed(longText), reason = "تغيّر نطاق الخدمة" });
            Assert.True(ok == HttpStatusCode.OK, ob.ToString());
            Assert.Equal("direct", ob.GetProperty("mode").GetString());
            Assert.Equal(2, ob.GetProperty("version").GetInt32());

            var after = await w.Form("P4", id);
            Assert.Equal(longText.Trim(), after.GetProperty("goals")[0].GetProperty("text").GetString());
            Assert.Equal("approved", after.GetProperty("record").GetProperty("state").GetString());
            // BR-CHG-04: الإصدار بمن طلبه واعتمده وسببه وما تغيّر، ويظهر للموظف
            var v = after.GetProperty("versions")[0];
            Assert.Equal(2, v.GetProperty("versionNo").GetInt32());
            Assert.Equal("direct", v.GetProperty("kind").GetString());
            Assert.Equal("تغيّر نطاق الخدمة", v.GetProperty("reason").GetString());
            Assert.Equal("المشرف", v.GetProperty("requestedBy").GetString());
            Assert.Contains(v.GetProperty("changes").EnumerateArray(), c => c.GetProperty("field").GetString() == "النص");
            Assert.Contains(v.GetProperty("changes").EnumerateArray(), c => c.GetProperty("field").GetString() == "القيمة المستهدفة" && c.GetProperty("after").GetString() == "95");
            var (_, notes) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["P4"]);
            Assert.Contains(notes.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-CHG");
            // AC-21: في سجل التدقيق بالقيمة قبل وبعد والسبب
            var (_, audit) = await w.Send(HttpMethod.Get, $"/api/audit?entity=plan&entityId={id}", w.Admin);
            var a = audit.EnumerateArray().First(x => x.GetProperty("action").GetString()!.StartsWith("تعديل مباشر"));
            Assert.Equal("تغيّر نطاق الخدمة", a.GetProperty("reason").GetString());
            Assert.False(string.IsNullOrEmpty(a.GetProperty("before").GetString()));

            // BR-CHG-03: في 5 ديسمبر (فُتح تقييم نهاية العام) يُغلق المسار
            AppClock.FixedUtc = At(12, 5);
            var closed = await w.Form("S1", id);
            Assert.Equal("closed", closed.GetProperty("change").GetProperty("mode").GetString());
            var (y1, yb) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["S1"], new { goals = Changed("هدف آخر"), reason = "سبب" });
            Assert.Equal(HttpStatusCode.BadRequest, y1);
            Assert.Contains("BR-CHG-03", yb.GetProperty("message").GetString());
            Assert.True((await w.Form("H1", id)).GetProperty("change").GetProperty("canGrantException").GetBoolean());
            var (x1, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/change-exception", w.Tokens["S1"], new { reason = "استثناء" });
            Assert.Equal(HttpStatusCode.Forbidden, x1);
            var (x2, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/change-exception", w.Tokens["H1"], new { reason = "قرار اللجنة" });
            Assert.Equal(HttpStatusCode.OK, x2);
            var (y2, y2b) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["S1"], new { goals = Changed("هدف آخر"), reason = "سبب مستجد" });
            Assert.True(y2 == HttpStatusCode.OK, y2b.ToString());
            Assert.Equal("request", y2b.GetProperty("mode").GetString());
            var (_, req) = await w.Send(HttpMethod.Get, $"/api/changes/{y2b.GetProperty("requestId").GetInt32()}", w.Tokens["H1"]);
            Assert.True(req.GetProperty("isException").GetBoolean());
            var (wd, _) = await w.Send(HttpMethod.Post, $"/api/changes/{y2b.GetProperty("requestId").GetInt32()}/withdraw", w.Tokens["S1"]);
            Assert.Equal(HttpStatusCode.NoContent, wd);
        }
        finally { AppClock.FixedUtc = World.Start; }
    }

    // AC-05 (الشق الثاني) وBR-CHG-02 وUS-11/US-12: بعد 31 مارس ينشأ طلب، والأهداف السابقة نافذة حتى قرار الموارد البشرية
    [Fact]
    public async Task AC05_request_after_first_quarter_needs_hr_decision()
    {
        var id = await w.Approved("P5", "S1");
        try
        {
            AppClock.FixedUtc = At(9, 10);
            var before = await GoalText("P5", id);
            var pdf = Convert.ToBase64String("%PDF-1.4 test"u8.ToArray());
            var (bad, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["S1"],
                new { goals = Changed("هدف بعد الربع الأول"), reason = "سبب", attachments = new[] { new { fileName = "x.exe", contentType = "", base64 = pdf } } });
            Assert.Equal(HttpStatusCode.BadRequest, bad);

            var (s, b) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["S1"],
                new { goals = Changed("هدف بعد الربع الأول"), reason = "تغيّرت أولويات الإدارة", attachments = new[] { new { fileName = "مذكرة.pdf", contentType = "application/pdf", base64 = pdf } } });
            Assert.True(s == HttpStatusCode.OK, b.ToString());
            Assert.Equal("request", b.GetProperty("mode").GetString());
            var rid = b.GetProperty("requestId").GetInt32();

            // الأهداف الحالية نافذة حتى الاعتماد، ولا يُرفع طلب ثانٍ
            Assert.Equal(before, await GoalText("P5", id));
            var (dup, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["S1"], new { goals = Changed("ثالث"), reason = "سبب" });
            Assert.Equal(HttpStatusCode.BadRequest, dup);
            var (_, hrNotes) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["H1"]);
            Assert.Contains(hrNotes.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-05N");

            // RP-03: يظهر في سجل الطلبات للموارد البشرية وللمدير، ولا يظهر لموظف آخر
            var (_, hrList) = await w.Send(HttpMethod.Get, $"/api/changes?cycleId={w.CycleId}", w.Tokens["H1"]);
            Assert.Contains(hrList.EnumerateArray(), x => x.GetProperty("id").GetInt32() == rid && x.GetProperty("state").GetString() == "awaiting_hr" && x.GetProperty("attachments").GetInt32() == 1);
            var (_, mgrList) = await w.Send(HttpMethod.Get, $"/api/changes?cycleId={w.CycleId}", w.Tokens["S1"]);
            Assert.Contains(mgrList.EnumerateArray(), x => x.GetProperty("id").GetInt32() == rid);
            var (_, otherList) = await w.Send(HttpMethod.Get, $"/api/changes?cycleId={w.CycleId}", w.Tokens["O1"]);
            Assert.DoesNotContain(otherList.EnumerateArray(), x => x.GetProperty("id").GetInt32() == rid);

            // التفاصيل والفروق والمرفق
            var (_, detail) = await w.Send(HttpMethod.Get, $"/api/changes/{rid}", w.Tokens["H1"]);
            Assert.True(detail.GetProperty("can").GetProperty("decide").GetBoolean());
            Assert.Contains(detail.GetProperty("diff").EnumerateArray(), c => c.GetProperty("field").GetString() == "النص");
            var aid = detail.GetProperty("attachments")[0].GetProperty("id").GetInt32();
            var (fs, _) = await w.Send(HttpMethod.Get, $"/api/changes/attachments/{aid}", w.Tokens["H1"]);
            Assert.Equal(HttpStatusCode.OK, fs);
            var (fo, _) = await w.Send(HttpMethod.Get, $"/api/changes/attachments/{aid}", w.Tokens["O1"]);
            Assert.Equal(HttpStatusCode.Forbidden, fo);

            // NT-05: تذكير الموارد البشرية بعد 3 أيام عمل بلا قرار
            AppClock.FixedUtc = At(9, 16);
            await w.Send(HttpMethod.Post, "/api/jobs/run", w.Admin);
            var (_, hrNotes2) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["H1"]);
            Assert.Contains(hrNotes2.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-05X");

            // القرار للمختص فقط، والإعادة تتطلب سبباً
            var (m1, _) = await w.Send(HttpMethod.Post, $"/api/changes/{rid}/decide", w.Tokens["S1"], new { decision = "approve" });
            Assert.Equal(HttpStatusCode.Forbidden, m1);
            var (n1, _) = await w.Send(HttpMethod.Post, $"/api/changes/{rid}/decide", w.Tokens["H1"], new { decision = "return", note = "" });
            Assert.Equal(HttpStatusCode.BadRequest, n1);
            var (n2, _) = await w.Send(HttpMethod.Post, $"/api/changes/{rid}/decide", w.Tokens["H1"], new { decision = "return", note = "أرفق محضر الاجتماع" });
            Assert.Equal(HttpStatusCode.OK, n2);
            Assert.Equal(before, await GoalText("P5", id));

            // المدير يحدّث الطلب ويعيد رفعه، ثم يعتمده المختص فتحل الأهداف الجديدة
            var (u, ub) = await w.Send(HttpMethod.Put, $"/api/changes/{rid}", w.Tokens["S1"],
                new { goals = Changed("هدف بعد الربع الأول المحدث"), reason = "تغيّرت أولويات الإدارة، والمحضر مرفق", attachments = new[] { new { fileName = "محضر.pdf", contentType = "application/pdf", base64 = pdf } } });
            Assert.True(u == HttpStatusCode.NoContent, ub.ToString());
            var (ap, apb) = await w.Send(HttpMethod.Post, $"/api/changes/{rid}/decide", w.Tokens["H1"], new { decision = "approve", note = "" });
            Assert.True(ap == HttpStatusCode.OK, apb.ToString());
            Assert.Equal("approved", apb.GetProperty("state").GetString());

            var after = await w.Form("P5", id);
            Assert.Equal("هدف بعد الربع الأول المحدث", after.GetProperty("goals")[0].GetProperty("text").GetString());
            var v = after.GetProperty("versions")[0];
            Assert.Equal("request", v.GetProperty("kind").GetString());
            Assert.Equal("المشرف", v.GetProperty("requestedBy").GetString());
            Assert.Equal("مختص إدارة الأداء", v.GetProperty("approvedBy").GetString());
            Assert.Equal(rid, v.GetProperty("changeRequestId").GetInt32());
            var (_, empNotes) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["P5"]);
            Assert.Contains(empNotes.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-05D");
            var (_, supNotes) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["S1"]);
            Assert.Contains(supNotes.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-05D");
            Assert.Contains(after.GetProperty("log").EnumerateArray(), l => l.GetProperty("stage").GetString() == "change" && l.GetProperty("action").GetString() == "approve");

            // RP-03: ملف Excel صالح (حزمة ZIP فيها ورقة العمل) ويتضمن الطلب
            var req = new HttpRequestMessage(HttpMethod.Get, $"/api/changes/export?cycleId={w.CycleId}");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", w.Tokens["H1"]);
            var res = await w.Http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            using var zip = new System.IO.Compression.ZipArchive(await res.Content.ReadAsStreamAsync());
            using var sheet = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            var xml = await sheet.ReadToEndAsync();
            Assert.Contains("أسباب", xml);
            Assert.Contains("تغيّرت أولويات الإدارة، والمحضر مرفق", xml);
        }
        finally { AppClock.FixedUtc = World.Start; }
    }

    // BR-CHK-01 وUS-09 وNT-03: ملاحظة المراجعة الدورية اختيارية من المدير، تبدأ في مارس، وتصل للموظف
    [Fact]
    public async Task Checkins_are_optional_manager_notes()
    {
        var id = await w.RecordOf("P3");
        try
        {
            AppClock.FixedUtc = At(2, 10);
            var (early, _) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/checkins/checkin1", w.Tokens["S1"], new { progress = "on_track", note = "تقدم جيد" });
            Assert.Equal(HttpStatusCode.BadRequest, early);

            AppClock.FixedUtc = At(3, 2);
            await w.Send(HttpMethod.Post, "/api/jobs/run", w.Admin);
            var (_, mgrNotes) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["S1"]);
            Assert.Contains(mgrNotes.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-03");

            var (emp, _) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/checkins/checkin1", w.Tokens["P3"], new { progress = "on_track", note = "ملاحظتي" });
            Assert.Equal(HttpStatusCode.Forbidden, emp);
            var (np, _) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/checkins/checkin1", w.Tokens["S1"], new { progress = "maybe", note = "تقدم" });
            Assert.Equal(HttpStatusCode.BadRequest, np);
            var (ok, ob) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/checkins/checkin1", w.Tokens["S1"],
                new { meetingDate = "2027-03-01", progress = "at_risk", note = "الهدف الثاني متأخر، واتفقنا على خطة لتداركه." });
            Assert.True(ok == HttpStatusCode.NoContent, ob.ToString());
            var (ok2, _) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}/checkins/checkin1", w.Tokens["S1"],
                new { meetingDate = "2027-03-01", progress = "on_track", note = "تدارك الموظف التأخر." });
            Assert.Equal(HttpStatusCode.NoContent, ok2);

            var form = await w.Form("P3", id);
            var c1 = form.GetProperty("checkIns").EnumerateArray().First(c => c.GetProperty("phase").GetString() == "checkin1");
            Assert.Equal("on_track", c1.GetProperty("note").GetProperty("progress").GetString());
            Assert.False(c1.GetProperty("canEdit").GetBoolean());
            var c2 = form.GetProperty("checkIns").EnumerateArray().First(c => c.GetProperty("phase").GetString() == "checkin2");
            Assert.False(c2.GetProperty("started").GetBoolean());
            var (_, empNotes) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["P3"]);
            Assert.Single(empNotes.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-CHK");
            var (_, team) = await w.Send(HttpMethod.Get, $"/api/planning/{w.CycleId}/team", w.Tokens["S1"]);
            Assert.Contains(team.GetProperty("direct").EnumerateArray(), r => r.GetProperty("id").GetInt32() == id && r.GetProperty("checkIn1").GetBoolean());

            // NT-04: قبل نهاية التعديل المباشر بـ 5 أيام عمل
            AppClock.FixedUtc = At(3, 25);
            await w.Send(HttpMethod.Post, "/api/jobs/run", w.Admin);
            var (_, mgrNotes2) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["S1"]);
            Assert.Contains(mgrNotes2.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-04");
        }
        finally { AppClock.FixedUtc = World.Start; }
    }

    // تعديل 4 ديسمبر 2026: كل موظف يطلب تغيير أهدافه؛ يعتمده مديره في فترة التعديل المباشر، ويؤيده للموارد البشرية بعدها
    [Fact]
    public async Task Employee_requests_goal_change()
    {
        var id = await w.Approved("Z5", "F1");
        try
        {
            AppClock.FixedUtc = At(3, 20);
            Assert.True((await w.Form("Z5", id)).GetProperty("change").GetProperty("canChange").GetBoolean());
            var (s1, b1) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["Z5"], new { goals = Changed("هدف يقترحه الموظف"), reason = "تغيّرت أولويات الإدارة" });
            Assert.True(s1 == HttpStatusCode.OK, b1.ToString());
            var rid = b1.GetProperty("requestId").GetInt32();
            Assert.Equal("رفع نسبة إنجاز المهام 1", await GoalText("Z5", id)); // النافذ لم يتغير
            Assert.True((await w.Form("F1", id)).GetProperty("change").GetProperty("canReview").GetBoolean());
            Assert.Contains((await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["F1"])).Body.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-05E");
            // الموظف لا يراجع طلبه، والإعادة تتطلب سبباً
            Assert.Equal(HttpStatusCode.Forbidden, (await w.Send(HttpMethod.Post, $"/api/changes/{rid}/review", w.Tokens["Z5"], new { decision = "approve" })).Status);
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Send(HttpMethod.Post, $"/api/changes/{rid}/review", w.Tokens["F1"], new { decision = "return", note = "" })).Status);
            Assert.Equal(HttpStatusCode.OK, (await w.Send(HttpMethod.Post, $"/api/changes/{rid}/review", w.Tokens["F1"], new { decision = "return", note = "وضّح المستهدف" })).Status);
            Assert.True((await w.Form("Z5", id)).GetProperty("change").GetProperty("canUpdate").GetBoolean());
            Assert.Equal(HttpStatusCode.NoContent, (await w.Send(HttpMethod.Put, $"/api/changes/{rid}", w.Tokens["Z5"], new { goals = Changed("هدف يقترحه الموظف بعد التوضيح"), reason = "تغيّرت أولويات الإدارة" })).Status);
            var (a1, ab1) = await w.Send(HttpMethod.Post, $"/api/changes/{rid}/review", w.Tokens["F1"], new { decision = "approve", note = "" });
            Assert.True(a1 == HttpStatusCode.OK, ab1.ToString());
            Assert.Equal("approved", ab1.GetProperty("state").GetString());
            Assert.Equal("هدف يقترحه الموظف بعد التوضيح", await GoalText("Z5", id));
            Assert.Contains((await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["Z5"])).Body.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-05R");

            // بعد نهاية الربع الأول: تأييد المدير يرفعه للموارد البشرية
            AppClock.FixedUtc = At(6, 1);
            var (s2, b2) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/changes", w.Tokens["Z5"], new { goals = Changed("هدف منتصف العام"), reason = "مشروع جديد" });
            Assert.True(s2 == HttpStatusCode.OK, b2.ToString());
            var rid2 = b2.GetProperty("requestId").GetInt32();
            var (a2, ab2) = await w.Send(HttpMethod.Post, $"/api/changes/{rid2}/review", w.Tokens["F1"], new { decision = "approve", note = "أؤيد" });
            Assert.True(a2 == HttpStatusCode.OK, ab2.ToString());
            Assert.Equal("awaiting_hr", ab2.GetProperty("state").GetString());
            Assert.Equal("هدف يقترحه الموظف بعد التوضيح", await GoalText("Z5", id));
            var (d, db) = await w.Send(HttpMethod.Post, $"/api/changes/{rid2}/decide", w.Tokens["H1"], new { decision = "approve", note = "" });
            Assert.True(d == HttpStatusCode.OK, db.ToString());
            Assert.Equal("هدف منتصف العام", await GoalText("Z5", id));
        }
        finally { AppClock.FixedUtc = World.Start; }
    }
}
