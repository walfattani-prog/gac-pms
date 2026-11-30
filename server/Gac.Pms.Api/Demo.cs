using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>
/// بيانات تجريبية لبيئة التجربة فقط (Seed:Demo): هيكل القطاع بأسماء موظفين مفترضة، حتى تُجرَّب المسارات
/// دون إدخال بيانات حقيقية في بيئة خارج المملكة (مستند الخطة، البيانات والترحيل). كلمة المرور من Seed:DemoPassword.
/// </summary>
public static class Demo
{
    public static async Task Seed(IConfiguration config, ILogger log)
    {
        var password = config["Seed:DemoPassword"] ?? "";
        if (password.Length < 8) { log.LogWarning("Seed:Demo needs Seed:DemoPassword (8+ characters)."); return; }
        await using var db = await Open();
        var adminId = await db.ExecuteScalarAsync<int?>("SELECT TOP 1 UserId FROM dbo.UserRoles WHERE RoleCode = 'admin' ORDER BY UserId");
        if (adminId is null) return;
        var me = new Session { UserId = adminId.Value, DisplayName = "التهيئة التجريبية", Roles = ["admin"] };

        // رقم، اسم، مسمى، درجة، إدارة تنفيذية، إدارة، رقم المدير
        var people = new (string No, string Name, string Title, string Grade, string Exec, string Dept, string Mgr)[]
        {
            ("D001", "ناصر العتيبي (تجريبي)", "نائب الرئيس للدعم المؤسسي", "15", "", "", "C001"),
            ("T001", "سامي الحربي (تجريبي)", "مدير تنفيذي لتقنية المعلومات والتحول الرقمي", "14", "1", "", "D001"),
            ("T002", "ريم القحطاني (تجريبي)", "مدير إدارة الحلول الرقمية", "12", "1", "الحلول الرقمية", "T001"),
            ("T003", "فهد الدوسري (تجريبي)", "مشرف تطوير التطبيقات", "10", "1", "الحلول الرقمية", "T002"),
            ("T004", "نورة الشهري (تجريبي)", "أخصائي أول تطوير تطبيقات", "9", "1", "الحلول الرقمية", "T003"),
            ("T005", "خالد المطيري (تجريبي)", "أخصائي تطوير تطبيقات", "8", "1", "الحلول الرقمية", "T003"),
            ("T006", "هيفاء الزهراني (تجريبي)", "مدير إدارة البنية التحتية", "12", "1", "البنية التحتية والعمليات", "T001"),
            ("T007", "عبدالله السبيعي (تجريبي)", "أخصائي أول أمن سيبراني", "9", "1", "البنية التحتية والعمليات", "T006"),
            ("T008", "منى الغامدي (تجريبي)", "محلل أعمال", "8", "1", "البنية التحتية والعمليات", "T006"),
            ("T009", "سلطان العنزي (تجريبي)", "سكرتير تنفيذي", "5", "1", "", "T001"),
            ("H001", "لمى الرشيد (تجريبي)", "مدير تنفيذي للموارد البشرية", "14", "2", "", "D001"),
            ("H002", "تركي البقمي (تجريبي)", "مدير إدارة الأداء والمواهب", "12", "2", "الأداء والمواهب", "H001"),
            ("H003", "أمل الحارثي (تجريبي)", "أخصائي أول إدارة أداء", "9", "2", "الأداء والمواهب", "H002"),
            ("H004", "ماجد الشمري (تجريبي)", "مسؤول شؤون موظفين", "6", "2", "الأداء والمواهب", "H002"),
            ("F001", "عبدالرحمن الجهني (تجريبي)", "مدير تنفيذي للشؤون المالية", "14", "3", "", "D001"),
            ("F002", "سارة المالكي (تجريبي)", "كبير المحاسبين", "10", "3", "المحاسبة", "F001"),
            ("F003", "يوسف العمري (تجريبي)", "محاسب أول", "9", "3", "المحاسبة", "F002"),
            ("F004", "بدر القرني (تجريبي)", "مساعد إداري", "4", "3", "المحاسبة", "F002"),
            ("S001", "وليد الأحمدي (تجريبي)", "مدير تنفيذي للخدمات المساندة", "14", "4", "", "D001"),
            ("S002", "حمد الخالدي (تجريبي)", "منسق أول أرشفة إلكترونية", "3", "4", "الاتصالات الإدارية", "S001"),
            ("S003", "عادل البلوي (تجريبي)", "منسق", "3", "4", "الاتصالات الإدارية", "S001"),
            ("S004", "علي الرويلي (تجريبي)", "سائق", "2", "4", "الخدمات العامة", "S001"),
            ("C002", "جواهر الفيفي (تجريبي)", "مدير تنفيذي للتواصل المؤسسي", "14", "5", "", "D001"),
            ("C003", "رنا الصاعدي (تجريبي)", "أخصائي أول تواصل", "9", "5", "الإعلام", "C002"),
        };
        var rows = new List<ImportRow> { new(1, "C001", "الرئيس التنفيذي (حساب مفترض)", "ceo@demo.gac", "الرئيس التنفيذي", "", "", "", "", "", "placeholder") };
        var i = 1;
        foreach (var p in people)
            rows.Add(new ImportRow(++i, p.No, p.Name, $"{p.No.ToLowerInvariant()}@demo.gac", p.Title, p.Grade, p.Exec, p.Dept, p.Mgr, "2020-01-01", "active"));
        var req = new ImportReq("qpr", "demo", rows, null, false);
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
        var plan = await Import.Plan(db, tx, req);
        if (!plan.CanApply) { log.LogWarning("Demo data has errors; skipped."); return; }
        await Import.Apply(db, tx, me, plan, req);
        var hash = Passwords.Hash(password);
        await db.ExecuteAsync("INSERT INTO dbo.Users (Email, DisplayName, PasswordHash, EmployeeId) SELECT Email, FullName, @hash, Id FROM dbo.Employees WHERE Email <> N''", new { hash }, tx);
        await db.ExecuteAsync(@"INSERT INTO dbo.UserRoles (UserId, RoleCode) SELECT u.Id, 'ceo' FROM dbo.Users u JOIN dbo.Employees e ON e.Id = u.EmployeeId WHERE e.EmployeeNo = 'C001';
INSERT INTO dbo.UserRoles (UserId, RoleCode) SELECT u.Id, 'deputy' FROM dbo.Users u JOIN dbo.Employees e ON e.Id = u.EmployeeId WHERE e.EmployeeNo = 'D001';
INSERT INTO dbo.UserRoles (UserId, RoleCode) SELECT u.Id, 'specialist' FROM dbo.Users u JOIN dbo.Employees e ON e.Id = u.EmployeeId WHERE e.EmployeeNo = 'H003';
INSERT INTO dbo.UserRoles (UserId, RoleCode) SELECT u.Id, 'hr_exec' FROM dbo.Users u JOIN dbo.Employees e ON e.Id = u.EmployeeId WHERE e.EmployeeNo = 'H001';", transaction: tx);
        await tx.CommitAsync();
        log.LogInformation("Seed:Demo — {Count} demo employees.", rows.Count);
    }

    /// <summary>
    /// بيئة التجربة فقط: تُطابَق كلمة مرور الحسابات التجريبية (@demo.gac) مع Seed:DemoPassword عند كل تشغيل،
    /// حتى لا تتعطل إذا غُيّر الإعداد بعد التهيئة الأولى. لا يمس حساب مدير النظام ولا أي حساب آخر.
    /// </summary>
    public static async Task SyncPasswords(IConfiguration config, ILogger log)
    {
        var password = config["Seed:DemoPassword"] ?? "";
        if (password.Length < 8) return;
        await using var db = await Open();
        var n = await db.ExecuteAsync("UPDATE dbo.Users SET PasswordHash = @hash WHERE Email LIKE N'%@demo.gac'", new { hash = Passwords.Hash(password) });
        log.LogInformation("Seed:Demo — demo passwords synced for {Count} accounts.", n);
    }
}
