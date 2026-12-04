using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Gac.Pms.Api;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

// الاختبارات تتشارك قاعدة بيانات واحدة ودورة واحدة، فتُنفَّذ تباعاً لا بالتوازي.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Gac.Pms.Tests;

/// <summary>
/// عالم الاختبار: يُبنى مرة واحدة لكل تشغيل. يستورد هيكلاً صغيراً بأرقام وظيفية ثابتة، وينشئ الحسابات،
/// ويثبّت الساعة على 5 يناير 2027، ويبني قائمة المشمولين في دورة 2027 ويطلقها.
/// </summary>
public sealed class World : IAsyncLifetime
{
    public WebApplicationFactory<Program> Factory { get; } = new();
    public HttpClient Http { get; private set; } = null!;
    public string Admin { get; private set; } = "";
    public int CycleId { get; private set; }
    public Dictionary<string, string> Tokens { get; } = [];
    public Dictionary<string, int> EmployeeIds { get; } = [];
    public const string Password = "Passw0rd-Test";
    public static readonly DateTime Start = new(2027, 1, 5, 6, 0, 0, DateTimeKind.Utc);

    // رقم، اسم، مسمى، درجة، إدارة تنفيذية، إدارة، المدير، المباشرة، الحالة
    public static readonly string[][] People =
    [
        ["C1", "الرئيس التنفيذي (مفترض)", "الرئيس التنفيذي", "", "", "", "", "", "placeholder"],
        ["D1", "نائب الرئيس", "نائب الرئيس للدعم المؤسسي", "15", "", "", "C1", "2015-01-01", "active"],
        ["E1", "المدير التنفيذي", "مدير تنفيذي لتقنية المعلومات", "14", "1", "", "D1", "2016-01-01", "active"],
        ["M1", "مدير الإدارة", "مدير إدارة التطبيقات", "12", "1", "التطبيقات", "E1", "2017-01-01", "active"],
        ["S1", "المشرف", "مشرف تطوير التطبيقات", "10", "1", "التطبيقات", "M1", "2018-01-01", "active"],
        ["P1", "الأخصائي الأول", "أخصائي أول تطوير", "9", "1", "التطبيقات", "S1", "2019-01-01", "active"],
        ["P3", "الأخصائي الأول الثاني", "أخصائي أول تحليل بيانات", "9", "1", "التطبيقات", "S1", "2019-01-01", "active"],
        ["P2", "المحلل", "محلل نظم", "8", "1", "التطبيقات", "M1", "2019-01-01", "active"],
        ["G1", "المفوَّض إليه", "أخصائي أول جودة", "9", "1", "التطبيقات", "M1", "2019-01-01", "active"],
        ["X1", "السكرتير التنفيذي", "سكرتير تنفيذي", "5", "1", "", "E1", "2019-01-01", "active"],
        ["N1", "الموظف الجديد", "أخصائي شبكات", "8", "1", "التطبيقات", "M1", "2027-08-15", "active"],
        ["F1", "المدير التنفيذي للمالية", "مدير تنفيذي للشؤون المالية", "14", "3", "", "D1", "2016-01-01", "active"],
        ["O1", "المحاسب", "محاسب", "8", "3", "المحاسبة", "F1", "2019-01-01", "active"],
        // المرحلة الثانية: موظفان لتغيير الأهداف، ومختص إدارة الأداء
        ["P4", "أخصائي التغيير المباشر", "أخصائي أول دعم فني", "9", "1", "التطبيقات", "S1", "2019-01-01", "active"],
        ["P5", "أخصائي طلب التغيير", "أخصائي أول اختبار", "9", "1", "التطبيقات", "S1", "2019-01-01", "active"],
        // المرحلة الثالثة: المراجعة نصف السنوية والأداء المنخفض
        ["P6", "أخصائي المتابعة", "أخصائي أول تشغيل", "9", "1", "التطبيقات", "S1", "2019-01-01", "active"],
        ["P7", "أخصائي الإخطار", "أخصائي أول توثيق", "9", "1", "التطبيقات", "S1", "2019-01-01", "active"],
        // المرحلة الرابعة: تقييم نهاية العام
        ["Y1", "أخصائي التقييم", "أخصائي أول بيانات", "9", "1", "التطبيقات", "S1", "2019-01-01", "active"],
        ["Y2", "أخصائي الإجازة المرضية", "أخصائي أول تكامل", "9", "1", "التطبيقات", "S1", "2019-01-01", "active"],
        // المرحلة الخامسة: وحدة معايرة من 11 مشمولاً وسكرتير تنفيذي في الإدارة التنفيذية 4
        ["K1", "مدير الخدمات", "مدير تنفيذي للخدمات المساندة", "14", "", "", "D1", "2016-01-01", "active"],
        ["K2", "موظف المعايرة 2", "أخصائي أول خدمات 2", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K3", "موظف المعايرة 3", "أخصائي أول خدمات 3", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K4", "موظف المعايرة 4", "أخصائي أول خدمات 4", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K5", "موظف المعايرة 5", "أخصائي أول خدمات 5", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K6", "موظف المعايرة 6", "أخصائي أول خدمات 6", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K7", "موظف المعايرة 7", "أخصائي أول خدمات 7", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K8", "موظف المعايرة 8", "أخصائي أول خدمات 8", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K9", "موظف المعايرة 9", "أخصائي أول خدمات 9", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K10", "موظف المعايرة 10", "أخصائي أول خدمات 10", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K11", "موظف المعايرة 11", "أخصائي أول خدمات 11", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K12", "موظف المعايرة 12", "أخصائي أول خدمات 12", "9", "4", "الخدمات العامة", "K1", "2019-01-01", "active"],
        ["K13", "سكرتير الخدمات", "سكرتير تنفيذي", "5", "4", "", "K1", "2019-01-01", "active"],
        ["R1", "المدير التنفيذي للموارد البشرية", "مدير تنفيذي للموارد البشرية", "14", "2", "", "D1", "2016-01-01", "active"],
        ["H1", "مختص إدارة الأداء", "أخصائي أول إدارة أداء", "9", "2", "الأداء", "D1", "2019-01-01", "active"],
        // المرحلة السادسة: الحالات الخاصة في المالية
        ["Z1", "محاسب منقول", "محاسب أول", "9", "3", "المحاسبة", "F1", "2019-01-01", "active"],
        ["Z2", "محاسب بإجازة بدون أجر", "محاسب ثان", "8", "3", "المحاسبة", "F1", "2019-01-01", "active"],
        ["Z3", "محاسب معار", "محاسب ثالث", "8", "3", "المحاسبة", "F1", "2019-01-01", "active"],
        ["Z4", "محاسب بإجازة مرضية", "محاسب رابع", "8", "3", "المحاسبة", "F1", "2019-01-01", "active"],
        ["Z5", "محاسب يطلب تغيير أهدافه", "محاسب أول", "9", "3", "المحاسبة", "F1", "2019-01-01", "active"],
    ];

    public async Task InitializeAsync()
    {
        AppClock.FixedUtc = Start;
        Http = Factory.CreateClient();
        Admin = await Login(Environment.GetEnvironmentVariable("Seed__AdminEmail") ?? "", Environment.GetEnvironmentVariable("Seed__AdminPassword") ?? "");

        var rows = People.Select((p, i) => new { rowNo = i + 1, employeeNo = p[0], fullName = p[1], email = p[0].ToLowerInvariant() + "@test.gac", jobTitle = p[2], grade = p[3],
            execDept = p[4], department = p[5], managerNo = p[6], hireDate = p[7], status = p[8] }).ToList();
        var (s, body) = await Send(HttpMethod.Post, "/api/import/employees/apply", Admin, new { source = "qpr", fileName = "world", rows });
        Assert.True(s == HttpStatusCode.OK, "import: " + body);

        var (_, emps) = await Send(HttpMethod.Get, "/api/employees", Admin);
        foreach (var e in emps.EnumerateArray()) EmployeeIds[e.GetProperty("employeeNo").GetString()!] = e.GetProperty("id").GetInt32();
        foreach (var p in People.Skip(1))
        {
            var (us, ub) = await Send(HttpMethod.Post, "/api/users", Admin, new { email = p[0].ToLowerInvariant() + "@test.gac", displayName = p[1], employeeId = EmployeeIds[p[0]],
                roles = p[0] == "D1" ? new[] { "deputy" } : p[0] == "H1" ? new[] { "specialist" } : p[0] == "R1" ? new[] { "hr_exec" } : Array.Empty<string>(), password = Password, mustChangePassword = false });
            Assert.True(us == HttpStatusCode.OK, "user: " + ub);
            Tokens[p[0]] = await Login(p[0].ToLowerInvariant() + "@test.gac", Password);
        }

        // حساب الرئيس التنفيذي (المفترض) لاعتماد النموذج والنتائج
        var (cs, cb) = await Send(HttpMethod.Post, "/api/users", Admin, new { email = "c1@test.gac", displayName = "الرئيس التنفيذي", employeeId = EmployeeIds["C1"], roles = new[] { "ceo" }, password = Password, mustChangePassword = false });
        Assert.True(cs == HttpStatusCode.OK, "ceo: " + cb);
        Tokens["C1"] = await Login("c1@test.gac", Password);

        var (_, cycles) = await Send(HttpMethod.Get, "/api/cycles", Admin);
        CycleId = cycles.EnumerateArray().First(c => c.GetProperty("year").GetInt32() == 2027).GetProperty("id").GetInt32();
        var (ss, sb) = await Send(HttpMethod.Post, $"/api/cycles/{CycleId}/sync", Admin);
        Assert.True(ss == HttpStatusCode.OK, "sync: " + sb);
        // الإطلاق بطلب يعتمده المدير التنفيذي للموارد البشرية
        var (ls, lb) = await Send(HttpMethod.Post, $"/api/cycles/{CycleId}/launch", Admin, new { reason = "إطلاق دورة 2027" });
        Assert.True(ls == HttpStatusCode.Accepted, "launch: " + lb);
        var (ds, db) = await Send(HttpMethod.Post, $"/api/cycles/requests/{lb.GetProperty("requestId").GetInt32()}/decide", Tokens["R1"], new { decision = "approve" });
        Assert.True(ds == HttpStatusCode.OK, "approve launch: " + db);
    }

    public Task DisposeAsync() { AppClock.FixedUtc = null; Factory.Dispose(); return Task.CompletedTask; }

    public async Task<(HttpStatusCode Status, JsonElement Body)> Send(HttpMethod method, string path, string? token = null, object? body = null)
    {
        var req = new HttpRequestMessage(method, path);
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        var res = await Http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        JsonElement json = default;
        if (text.TrimStart().StartsWith('{') || text.TrimStart().StartsWith('[')) json = JsonDocument.Parse(text).RootElement.Clone();
        return (res.StatusCode, json);
    }

    public async Task<string> Login(string email, string password)
    {
        var (status, body) = await Send(HttpMethod.Post, "/api/auth/login", null, new { email, password });
        Assert.True(status == HttpStatusCode.OK, $"login {email}: {body}");
        return body.GetProperty("token").GetString()!;
    }

    public async Task<int> RecordOf(string no)
    {
        var (s, b) = await Send(HttpMethod.Get, $"/api/planning/{CycleId}/mine", Tokens[no]);
        Assert.Equal(HttpStatusCode.OK, s);
        return b.GetProperty("id").GetInt32();
    }

    public async Task<JsonElement> Form(string no, int record)
    {
        var (s, b) = await Send(HttpMethod.Get, $"/api/planning/records/{record}", Tokens[no]);
        Assert.True(s == HttpStatusCode.OK, "form: " + b);
        return b;
    }

    /// <summary>سجل معتمد بأربعة أهداف متساوية: يرسل الموظف، ويعتمد المدير، ويوافق الموظف.</summary>
    /// <summary>فتح مرحلة بطلب من المختص واعتماد المدير التنفيذي للموارد البشرية.</summary>
    public async Task OpenPhase(string code)
    {
        var (s, b) = await Send(HttpMethod.Post, $"/api/cycles/{CycleId}/phases/{code}/open", Tokens["H1"], new { reason = "حلّ موعد المرحلة" });
        if (s == HttpStatusCode.BadRequest && b.GetProperty("message").GetString() == "المرحلة مفتوحة.") return;
        Assert.True(s == HttpStatusCode.Accepted, "open: " + b);
        var (d, db) = await Send(HttpMethod.Post, $"/api/cycles/requests/{b.GetProperty("requestId").GetInt32()}/decide", Tokens["R1"], new { decision = "approve" });
        Assert.True(d == HttpStatusCode.OK, "approve open: " + db);
    }

    public async Task<int> Approved(string no, string manager)
    {
        var id = await RecordOf(no);
        var form = await Form(no, id);
        var goals = new[] { Smart(1, 25), Smart(2, 25), Smart(3, 25), Smart(4, 25) };
        var (s, b) = await Send(HttpMethod.Put, $"/api/planning/records/{id}", Tokens[no], new { goals, devPlan = new[] { Dev(form) }, submit = true });
        Assert.True(s == HttpStatusCode.OK, b.ToString());
        var (a, ab) = await Send(HttpMethod.Post, $"/api/planning/records/{id}/approve", Tokens[manager]);
        Assert.True(a == HttpStatusCode.OK, ab.ToString());
        var (c, cb) = await Send(HttpMethod.Post, $"/api/planning/records/{id}/consent", Tokens[no]);
        Assert.True(c == HttpStatusCode.OK, cb.ToString());
        return id;
    }

    public static object Smart(int i, decimal weight) => new
    {
        kind = "smart", text = $"رفع نسبة إنجاز المهام {i}", targetType = "pct", targetValue = 90, direction = "up",
        formula = "المنجز ÷ المستهدف", dataSource = "نظام المهام", startDate = "2027-01-01", endDate = "2027-12-31", weight,
    };

    /// <summary>بند تطوير صحيح من أول جدارة مسندة في النموذج.</summary>
    public static object Dev(JsonElement form)
    {
        var c = form.GetProperty("competencies").EnumerateArray().First();
        var e = c.GetProperty("elements").EnumerateArray().First();
        return new
        {
            competencyId = c.GetProperty("id").GetInt32(), elementId = e.GetProperty("id").GetInt32(), currentMastery = 1, targetMastery = 2, priority = "high",
            devGoal = "تحسين مهارة الإنصات", methods = new[] { "internal", "reading" }, activity = "حضور برنامج داخلي", measure = "إكمال البرنامج", targetQuarter = 2,
        };
    }
}

[CollectionDefinition("world")]
public sealed class WorldCollection : ICollectionFixture<World>;
