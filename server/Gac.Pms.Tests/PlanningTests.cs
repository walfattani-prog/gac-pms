using System.Net;
using System.Text.Json;
using Gac.Pms.Api;
using Xunit;

namespace Gac.Pms.Tests;

/// <summary>معايير قبول المرحلة الأولى (مستند الخطة): AC من وثيقة المتطلبات، وP1 المضافة لهذه المرحلة.</summary>
[Collection("world")]
public sealed class PlanningTests(World w)
{
    private static string Rules(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("issues", out var i) ? string.Join(" ", i.EnumerateArray().Select(x => x.GetProperty("rule").GetString())) : body.ToString();

    [Fact]
    public async Task Health_and_bootstrap()
    {
        var (s, b) = await w.Send(HttpMethod.Get, "/api/health");
        Assert.Equal(HttpStatusCode.OK, s);
        Assert.True(b.GetProperty("ok").GetBoolean());
        var (bs, bb) = await w.Send(HttpMethod.Get, "/api/bootstrap", w.Tokens["P1"]);
        Assert.Equal(HttpStatusCode.OK, bs);
        Assert.Equal(5, bb.GetProperty("execDepts").GetArrayLength());
        Assert.Contains(bb.GetProperty("scales").EnumerateArray(), x => x.GetProperty("scaleCode").GetString() == "goal" && x.GetProperty("level").GetInt32() == 4 && x.GetProperty("name").GetString() == "تجاوز التوقعات");
    }

    [Fact]
    public async Task Library_was_imported_from_the_workshop_deck()
    {
        var (_, cfg) = await w.Send(HttpMethod.Get, $"/api/cycles/{w.CycleId}/config", w.Admin);
        Assert.Equal(9, cfg.GetProperty("competencies").GetArrayLength());
        Assert.Equal(31, cfg.GetProperty("elementsLibrary").GetArrayLength());
        Assert.Equal(31 * 4, cfg.GetProperty("indicators").GetArrayLength());
        Assert.Equal(4, cfg.GetProperty("standards").GetArrayLength());
        Assert.Equal(20, cfg.GetProperty("standardLevels").GetArrayLength());
    }

    // AC-01: 3 أهداف، أو وزن 12% لأحدها، أو مجموع 95% ← يُرفض الإرسال برسالة تسمي القاعدة
    [Fact]
    public async Task AC01_goal_count_and_weights_are_enforced()
    {
        var id = await w.RecordOf("P3");
        var form = await w.Form("P3", id);
        var dev = new[] { World.Dev(form) };
        var three = new[] { World.Smart(1, 34), World.Smart(2, 33), World.Smart(3, 33) };
        var (s1, b1) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["P3"], new { goals = three, devPlan = dev, submit = true });
        Assert.Equal((HttpStatusCode)422, s1);
        Assert.Contains("BR-PLN-01", Rules(b1));
        var light = new[] { World.Smart(1, 12), World.Smart(2, 30), World.Smart(3, 30), World.Smart(4, 28) };
        var (s2, b2) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["P3"], new { goals = light, devPlan = dev, submit = true });
        Assert.Equal((HttpStatusCode)422, s2);
        Assert.Contains("BR-PLN-02", Rules(b2));
        var short95 = new[] { World.Smart(1, 25), World.Smart(2, 25), World.Smart(3, 25), World.Smart(4, 20) };
        var (s3, b3) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["P3"], new { goals = short95, devPlan = dev, submit = true });
        Assert.Equal((HttpStatusCode)422, s3);
        Assert.Contains("BR-PLN-02", Rules(b3));
        // الحفظ مسودةً مسموح مع المخالفات
        var (s4, b4) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["P3"], new { goals = short95, devPlan = dev, submit = false });
        Assert.True(s4 == HttpStatusCode.OK, b4.ToString());
        Assert.Equal("draft", b4.GetProperty("state").GetString());
    }

    // المسار الكامل: إرسال ← اعتماد المشرف (المدير المباشر) ← موافقة الموظف، مع إصدار وسجل تدقيق (AC-21، P1-06)
    [Fact]
    public async Task Full_flow_with_supervisor_as_direct_manager()
    {
        var id = await w.RecordOf("P1");
        var form = await w.Form("P1", id);
        var goals = new[] { World.Smart(1, 25), World.Smart(2, 25), World.Smart(3, 25), World.Smart(4, 25) };
        var (s, b) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["P1"], new { goals, devPlan = new[] { World.Dev(form) }, submit = true });
        Assert.True(s == HttpStatusCode.OK, b.ToString());
        Assert.Equal("awaiting_manager", b.GetProperty("state").GetString());

        // P1-06: المدير (مدير المشرف) يطّلع ويعلّق ولا يعتمد
        var (ms, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/approve", w.Tokens["M1"]);
        Assert.Equal(HttpStatusCode.Forbidden, ms);
        var (cs, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/comments", w.Tokens["M1"], new { text = "اربط الهدف الأول بمؤشر الإدارة." });
        Assert.Equal(HttpStatusCode.NoContent, cs);
        var supForm = await w.Form("S1", id);
        Assert.True(supForm.GetProperty("can").GetProperty("approve").GetBoolean());
        Assert.Contains(supForm.GetProperty("comments").EnumerateArray(), c => c.GetProperty("kind").GetString() == "next_level");
        // ملاحظة مدير المدير تصل للمدير المباشر إشعاراً، ولا تصل للموظف
        var (_, supNotes) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["S1"]);
        Assert.Contains(supNotes.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-NL" && n.GetProperty("cycleEmployeeId").GetInt32() == id
            && n.GetProperty("body").GetString()!.Contains("اربط الهدف الأول"));
        var (_, empNotes) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["P1"]);
        Assert.DoesNotContain(empNotes.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-NL");

        // الإعادة تتطلب سبباً
        var (rs, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/return", w.Tokens["S1"], new { reason = "" });
        Assert.Equal(HttpStatusCode.BadRequest, rs);

        var (as1, ab) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/approve", w.Tokens["S1"]);
        Assert.True(as1 == HttpStatusCode.OK, ab.ToString());
        Assert.Equal("awaiting_consent", ab.GetProperty("state").GetString());
        var (cs2, cb) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/consent", w.Tokens["P1"]);
        Assert.True(cs2 == HttpStatusCode.OK, cb.ToString());
        Assert.Equal("approved", cb.GetProperty("state").GetString());

        var done = await w.Form("P1", id);
        Assert.Equal(1, done.GetProperty("record").GetProperty("planVersion").GetInt32());
        Assert.False(done.GetProperty("can").GetProperty("edit").GetBoolean());
        Assert.True(done.GetProperty("log").GetArrayLength() >= 3);

        // AC-21: التغيير في السجل بالقيمة قبل وبعد والمستخدم والوقت
        var (_, audit) = await w.Send(HttpMethod.Get, $"/api/audit?entity=plan&entityId={id}", w.Admin);
        var submit = audit.EnumerateArray().First(a => a.GetProperty("action").GetString() == "إرسال الأهداف للمدير");
        Assert.Equal("الأخصائي الأول", submit.GetProperty("userName").GetString());
        Assert.False(string.IsNullOrEmpty(submit.GetProperty("after").GetString()));
        Assert.False(string.IsNullOrEmpty(submit.GetProperty("before").GetString()));
    }

    // AC-02: موظف معيّن في 15 أغسطس بهدفين ← يُقبل، ويُوسم غير مستحق وغير مشمول بالتصنيف
    [Fact]
    public async Task AC02_new_hire_between_july_and_october()
    {
        var (_, roster) = await w.Send(HttpMethod.Get, $"/api/cycles/{w.CycleId}/roster", w.Admin);
        var n1 = roster.EnumerateArray().First(r => r.GetProperty("employeeNo").GetString() == "N1");
        Assert.Equal("SC-02", n1.GetProperty("specialCase").GetString());
        Assert.Equal("no", n1.GetProperty("rewardEligible").GetString());
        Assert.True(n1.GetProperty("forcedExcluded").GetBoolean());
        var id = await w.RecordOf("N1");
        var form = await w.Form("N1", id);
        // الحد الأعلى لوزن الهدف 55% (تعديل 4 ديسمبر 2026)
        var heavy = new[] { World.Smart(1, 60), World.Smart(2, 40) };
        var (sh, bh) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["N1"], new { goals = heavy, devPlan = new[] { World.Dev(form) }, submit = true });
        Assert.Equal((HttpStatusCode)422, sh);
        Assert.Contains(bh.GetProperty("issues").EnumerateArray(), i => i.GetProperty("message").GetString()!.Contains("أعلى من 55"));
        var goals = new[] { World.Smart(1, 55), World.Smart(2, 45) };
        var (s, b) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["N1"], new { goals, devPlan = new[] { World.Dev(form) }, submit = true });
        Assert.True(s == HttpStatusCode.OK, b.ToString());
    }

    // AC-03 وAC-04: القائد بهدفين نوعيين والحد الأدنى 3 ← يُرفض؛ والهدف النوعي من البنك فقط
    [Fact]
    public async Task AC03_AC04_qualitative_goals_for_leaders()
    {
        var id = await w.RecordOf("M1");
        var form = await w.Form("M1", id);
        var bank = form.GetProperty("qualBank").EnumerateArray().Select(q => q.GetProperty("id").GetInt32()).ToList();
        Assert.True(bank.Count >= 4);
        object Q(int qid, decimal weight) => new { kind = "qual", qualGoalId = qid, weight };
        var dev = new[] { World.Dev(form) };
        var two = new object[] { World.Smart(1, 20), World.Smart(2, 20), World.Smart(3, 20), Q(bank[0], 20), Q(bank[1], 20) };
        var (s1, b1) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["M1"], new { goals = two, devPlan = dev, submit = true });
        Assert.Equal((HttpStatusCode)422, s1);
        Assert.Contains("BR-PLN-08", Rules(b1));
        var typed = new object[] { World.Smart(1, 25), new { kind = "qual", text = "هدف مكتوب يدوياً", weight = 25 }, Q(bank[0], 25), Q(bank[1], 25) };
        var (s2, b2) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["M1"], new { goals = typed, devPlan = dev, submit = true });
        Assert.Equal((HttpStatusCode)422, s2);
        Assert.Contains("BR-PLN-07", Rules(b2));
        var ok = new object[] { World.Smart(1, 25), Q(bank[0], 25), Q(bank[1], 25), Q(bank[2], 25) };
        var (s3, b3) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["M1"], new { goals = ok, devPlan = dev, submit = true });
        Assert.True(s3 == HttpStatusCode.OK, b3.ToString());
    }

    // P1-01: المشرف ← الجدارات الأساسية الخمس و«القيادة بالتأثير» بمستواها المستهدف
    [Fact]
    public async Task P101_supervisor_competencies()
    {
        var id = await w.RecordOf("S1");
        var form = await w.Form("S1", id);
        var comps = form.GetProperty("competencies").EnumerateArray().ToList();
        Assert.Equal(6, comps.Count);
        var lead = comps.Single(c => c.GetProperty("kind").GetString() == "leadership");
        Assert.Equal("القيادة بالتأثير", lead.GetProperty("name").GetString());
        Assert.Equal(1, lead.GetProperty("mastery").GetInt32());
        Assert.All(comps.Where(c => c.GetProperty("kind").GetString() == "core"), c => Assert.Equal(2, c.GetProperty("mastery").GetInt32()));
        Assert.All(comps, c => Assert.All(c.GetProperty("elements").EnumerateArray(), e => Assert.False(string.IsNullOrEmpty(e.GetProperty("indicator").GetString()))));
        Assert.Equal(60m, form.GetProperty("elements").EnumerateArray().Single(e => e.GetProperty("code").GetString() == "goals").GetProperty("weight").GetDecimal());
    }

    // P1-02: السكرتير التنفيذي ← بلا أهداف، ومعايير الأداء الأربعة بأوزان 50/50
    [Fact]
    public async Task P102_executive_secretary_uses_standards()
    {
        var id = await w.RecordOf("X1");
        var form = await w.Form("X1", id);
        Assert.False(form.GetProperty("level").GetProperty("hasGoals").GetBoolean());
        Assert.Equal(4, form.GetProperty("standards").GetArrayLength());
        Assert.All(form.GetProperty("elements").EnumerateArray(), e => Assert.Equal(50m, e.GetProperty("weight").GetDecimal()));
        var (s, b) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["X1"], new { goals = new[] { World.Smart(1, 100) }, devPlan = new[] { World.Dev(form) }, submit = true });
        Assert.Equal((HttpStatusCode)422, s);
        Assert.Contains("BR-PLN-10", Rules(b));
        var (s2, b2) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["X1"], new { goals = Array.Empty<object>(), devPlan = new[] { World.Dev(form) }, submit = true });
        Assert.True(s2 == HttpStatusCode.OK, b2.ToString());
    }

    // P1-03: لم يوافق الموظف خلال 5 أيام عمل ← اعتماد باعتماد المدير مع تسجيله، وتذكير في اليوم الثالث
    [Fact]
    public async Task P103_consent_timeout_auto_approves()
    {
        var id = await w.RecordOf("P2");
        var form = await w.Form("P2", id);
        var goals = new[] { World.Smart(1, 25), World.Smart(2, 25), World.Smart(3, 25), World.Smart(4, 25) };
        var (s, b) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["P2"], new { goals, devPlan = new[] { World.Dev(form) }, submit = true });
        Assert.True(s == HttpStatusCode.OK, b.ToString());
        var (a, ab) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/approve", w.Tokens["M1"]);
        Assert.True(a == HttpStatusCode.OK, ab.ToString());
        try
        {
            // الثلاثاء 5 يناير + 3 أيام عمل = الأحد 10 يناير: تذكير فقط
            AppClock.FixedUtc = World.Start.AddDays(5);
            var (_, r1) = await w.Send(HttpMethod.Post, "/api/jobs/run", w.Admin);
            Assert.Equal("awaiting_consent", (await w.Form("P2", id)).GetProperty("record").GetProperty("state").GetString());
            // بعد 5 أيام عمل كاملة (الأربعاء 13 يناير هو السادس): اعتماد آلي
            AppClock.FixedUtc = World.Start.AddDays(8);
            var (_, r2) = await w.Send(HttpMethod.Post, "/api/jobs/run", w.Admin);
            Assert.True(r2.GetProperty("autoApproved").GetInt32() >= 1, r2.ToString());
        }
        finally { AppClock.FixedUtc = World.Start; }
        var done = await w.Form("P2", id);
        Assert.Equal("approved", done.GetProperty("record").GetProperty("state").GetString());
        Assert.True(done.GetProperty("record").GetProperty("autoApproved").GetBoolean());
        Assert.Contains(done.GetProperty("log").EnumerateArray(), l => l.GetProperty("action").GetString() == "auto_approve");
        var (_, notes) = await w.Send(HttpMethod.Get, "/api/notifications", w.Tokens["P2"]);
        Assert.Contains(notes.EnumerateArray(), n => n.GetProperty("code").GetString() == "NT-02E");
    }

    // P1-04: المفوَّض إليه يعتمد نيابةً عن المدير، ويُسجَّل باسمه نيابةً عنه
    [Fact]
    public async Task P104_delegation()
    {
        var id = await w.RecordOf("G1");
        var form = await w.Form("G1", id);
        var goals = new[] { World.Smart(1, 25), World.Smart(2, 25), World.Smart(3, 25), World.Smart(4, 25) };
        var (s, b) = await w.Send(HttpMethod.Put, $"/api/planning/records/{id}", w.Tokens["G1"], new { goals, devPlan = new[] { World.Dev(form) }, submit = true });
        Assert.True(s == HttpStatusCode.OK, b.ToString());
        // المفوَّض إليه P1 (من فريق آخر) لا يعتمد قبل التفويض
        var (before, _) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/approve", w.Tokens["P1"]);
        Assert.Equal(HttpStatusCode.Forbidden, before);
        var (ds, db) = await w.Send(HttpMethod.Post, "/api/delegations", w.Tokens["M1"], new
        {
            fromEmployeeId = w.EmployeeIds["M1"], toEmployeeId = w.EmployeeIds["P1"], startDate = "2027-01-01", endDate = "2027-01-20", reason = "إجازة",
        });
        Assert.True(ds == HttpStatusCode.OK, db.ToString());
        var (a, ab) = await w.Send(HttpMethod.Post, $"/api/planning/records/{id}/approve", w.Tokens["P1"]);
        Assert.True(a == HttpStatusCode.OK, ab.ToString());
        var done = await w.Form("G1", id);
        var log = done.GetProperty("log").EnumerateArray().Last();
        Assert.Equal("approve", log.GetProperty("action").GetString());
        Assert.Equal("مدير الإدارة", log.GetProperty("onBehalfOf").GetString());
        Assert.Equal("الأخصائي الأول", log.GetProperty("actor").GetString());
        // انتهاء التفويض يسحب النيابة
        await w.Send(HttpMethod.Post, $"/api/delegations/{db.GetProperty("id").GetInt32()}/cancel", w.Tokens["M1"]);
        var (_, team) = await w.Send(HttpMethod.Get, $"/api/planning/{w.CycleId}/team", w.Tokens["P1"]);
        Assert.DoesNotContain(team.GetProperty("direct").EnumerateArray(), r => r.GetProperty("id").GetInt32() == id);
    }

    // P1-05: لا يرى موظف سجلاً خارج نطاقه، ولا يظهر في قائمة الموظفين
    [Fact]
    public async Task P105_scope()
    {
        var other = await w.RecordOf("O1");
        var (s, _) = await w.Send(HttpMethod.Get, $"/api/planning/records/{other}", w.Tokens["P1"]);
        Assert.Equal(HttpStatusCode.Forbidden, s);
        var (s2, _) = await w.Send(HttpMethod.Get, $"/api/planning/records/{other}", w.Tokens["E1"]);
        Assert.Equal(HttpStatusCode.Forbidden, s2);
        var (s3, _) = await w.Send(HttpMethod.Get, $"/api/planning/records/{other}", w.Tokens["D1"]);
        Assert.Equal(HttpStatusCode.OK, s3);
        var (_, emps) = await w.Send(HttpMethod.Get, "/api/employees", w.Tokens["E1"]);
        Assert.DoesNotContain(emps.EnumerateArray(), e => e.GetProperty("employeeNo").GetString() == "O1");
        Assert.Contains(emps.EnumerateArray(), e => e.GetProperty("employeeNo").GetString() == "P1");
    }

    // P1-07: ملف فيه مدير مباشر غير موجود ← يظهر الخطأ ولا يُحفظ شيء
    [Fact]
    public async Task P107_import_with_unknown_manager_is_rejected()
    {
        var rows = new[] { new { rowNo = 1, employeeNo = "Z9", fullName = "موظف", jobTitle = "أخصائي", grade = "8", execDept = "1", department = "", managerNo = "NOPE", hireDate = "2020-01-01", status = "" } };
        var (ps, pb) = await w.Send(HttpMethod.Post, "/api/import/employees/preview", w.Admin, new { source = "hr_file", fileName = "t.xlsx", rows });
        Assert.Equal(HttpStatusCode.OK, ps);
        Assert.False(pb.GetProperty("canApply").GetBoolean());
        Assert.Contains("NOPE", pb.GetProperty("rows")[0].GetProperty("errors")[0].GetString());
        var (s, _) = await w.Send(HttpMethod.Post, "/api/import/employees/apply", w.Admin, new { source = "hr_file", fileName = "t.xlsx", rows });
        Assert.Equal((HttpStatusCode)422, s);
        var (_, emps) = await w.Send(HttpMethod.Get, "/api/employees", w.Admin);
        Assert.DoesNotContain(emps.EnumerateArray(), e => e.GetProperty("employeeNo").GetString() == "Z9");
    }

    // AC-12 وP1-08: مجموع الأوزان 100% بالضبط، والتعديل بعد الإطلاق بقرار موثق فقط
    [Fact]
    public async Task AC12_P108_weights_and_lock()
    {
        var (_, cfg) = await w.Send(HttpMethod.Get, $"/api/cycles/{w.CycleId}/config", w.Admin);
        var levels = cfg.GetProperty("levels").EnumerateArray().Select(l =>
        {
            var code = l.GetProperty("code").GetString()!;
            var els = cfg.GetProperty("elements").EnumerateArray().Where(e => e.GetProperty("levelCode").GetString() == code)
                .Select(e => new { code = e.GetProperty("code").GetString(), name = e.GetProperty("name").GetString(), weight = e.GetProperty("weight").GetDecimal(), maxScore = e.GetProperty("maxScore").GetDecimal(), source = "form" }).ToList<object>();
            if (code == "manager") els.Add(new { code = "r360", name = "تقييم 360", weight = 10m, maxScore = 5m, source = "manual" });
            return new { code, name = l.GetProperty("name").GetString(), hasGoals = l.GetProperty("hasGoals").GetBoolean(), hasStandards = l.GetProperty("hasStandards").GetBoolean(), isLeader = l.GetProperty("isLeader").GetBoolean(), elements = els };
        }).ToList();
        var (s1, b1) = await w.Send(HttpMethod.Put, $"/api/cycles/{w.CycleId}/levels", w.Admin, new { levels, reason = "قرار رقم 1" });
        Assert.Equal(HttpStatusCode.BadRequest, s1);
        Assert.Contains("BR-CFG-01", b1.GetProperty("message").GetString());

        var (_, settings) = await w.Send(HttpMethod.Get, $"/api/cycles/{w.CycleId}/config", w.Admin);
        var st = settings.GetProperty("settings");
        var body = new
        {
            minGoals = 4, maxGoals = 6, minGoalWeight = 15, minQualGoals = 3, minGoalMonths = 3, consentDays = 5, consentReminderDay = 3, actionReminderDays = 3, newHirePlanDays = 30,
            directChangeUntil = "2027-03-31", goalTextMax = 100, devGoalMax = 100, devMethodsMax = 3, startDate = "2027-01-01", endDate = "2028-01-31", reason = "",
        };
        var (s2, b2) = await w.Send(HttpMethod.Put, $"/api/cycles/{w.CycleId}/settings", w.Admin, body);
        Assert.Equal(HttpStatusCode.BadRequest, s2);
        Assert.Contains("BR-CFG-04", b2.GetProperty("message").GetString());
        Assert.Equal(4, st.GetProperty("minGoals").GetInt32());
    }

    // الحسابات: الموظف لا يدير المستخدمين، ولا يطلق الدورات
    [Fact]
    public async Task Roles_are_enforced()
    {
        var (s1, _) = await w.Send(HttpMethod.Get, "/api/users", w.Tokens["P1"]);
        Assert.Equal(HttpStatusCode.Forbidden, s1);
        var (s2, _) = await w.Send(HttpMethod.Post, $"/api/cycles/{w.CycleId}/launch", w.Tokens["E1"]);
        Assert.Equal(HttpStatusCode.Forbidden, s2);
        var (s3, _) = await w.Send(HttpMethod.Get, "/api/bootstrap");
        Assert.Equal(HttpStatusCode.Unauthorized, s3);
    }
}
