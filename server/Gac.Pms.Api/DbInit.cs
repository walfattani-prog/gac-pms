using System.Reflection;
using Dapper;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>
/// تهيئة قاعدة البيانات عند أول تشغيل: إن كانت فارغة يُنفَّذ المخطط (db/schema.sql) والبيانات المرجعية (db/seed.sql)
/// المضمَّنان في التطبيق. ثم مدير النظام الأول من الإعدادات، والبيانات التجريبية (Seed:Demo) لبيئة التجربة فقط.
/// </summary>
public static class DbInit
{
    private static string Resource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException("Missing embedded resource " + name);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public static async Task Run(IConfiguration config, ILogger log)
    {
        await using var db = await Open();
        var fresh = await db.ExecuteScalarAsync<int?>("SELECT OBJECT_ID('dbo.Sectors')") is null;
        if (fresh)
        {
            log.LogInformation("Empty database: applying schema and reference data.");
            // المخطط فيه EXEC لإنشاء القادح، فيُنفَّذ دفعة واحدة؛ والبيانات المرجعية دفعة واحدة لأن متغيراتها مترابطة.
            await using var tx = await db.BeginTransactionAsync();
            await db.ExecuteAsync(Resource("schema.sql"), transaction: tx, commandTimeout: 300);
            await db.ExecuteAsync(Resource("seed.sql"), transaction: tx, commandTimeout: 300);
            await tx.CommitAsync();
        }

        var email = (config["Seed:AdminEmail"] ?? "").Trim().ToLowerInvariant();
        var password = config["Seed:AdminPassword"] ?? "";
        if (email != "" && password.Length >= 8 && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users") == 0)
        {
            var name = config["Seed:AdminName"] ?? "مدير النظام";
            var id = await db.ExecuteScalarAsync<int>(
                "INSERT INTO dbo.Users (Email, DisplayName, PasswordHash) OUTPUT INSERTED.Id VALUES (@email, @name, @hash)",
                new { email, name, hash = Passwords.Hash(password) });
            // يقوم مدير النظام بدور مختص إدارة الأداء مؤقتاً حتى يُسمّى (مستند الخطة، المخاطر).
            await db.ExecuteAsync("INSERT INTO dbo.UserRoles (UserId, RoleCode) VALUES (@id, 'admin'), (@id, 'specialist')", new { id });
            log.LogInformation("Created the first system administrator.");
        }

        if (fresh && config.GetValue<bool>("Seed:Demo")) await Demo.Seed(config, log);
        else if (config.GetValue<bool>("Seed:Demo")) await Demo.SyncPasswords(config, log);
    }
}
