using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Gac.Pms.Api;

/// <summary>خطأ يُعاد للواجهة برسالة عربية ورمز حالة.</summary>
public class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>المستخدم الحالي: حسابه وملفه الوظيفي وأدواره المسندة.</summary>
public sealed class Session
{
    public int UserId { get; set; }
    public string DisplayName { get; set; } = "";
    public string Email { get; set; } = "";
    public int? EmployeeId { get; set; }
    public bool MustChangePassword { get; set; }
    public List<string> Roles { get; set; } = [];
    public bool Has(params string[] roles) => roles.Any(Roles.Contains);
    /// <summary>من يرى سجلات الهيئة كلها: مدير النظام، مختص إدارة الأداء، المدير التنفيذي للموارد البشرية، الرئيس التنفيذي.</summary>
    public bool SeesAll => Has("admin", "specialist", "hr_exec", "ceo");
}

/// <summary>دوال مشتركة: الاتصال، المستخدم الحالي، النطاق التنظيمي، سجل التدقيق.</summary>
public static class Core
{
    public static string ConnectionString { get; set; } = "";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>أخطاء عابرة في Azure SQL، منها استئناف قاعدة البيانات بعد إيقافها التلقائي عند الخمول.</summary>
    private static readonly int[] Transient = [40613, 40197, 40501, 49918, 49919, 49920, 4060, 4221, 10928, 10929, 233, 64, -2];

    public static async Task<SqlConnection> Open()
    {
        for (var attempt = 1; ; attempt++)
        {
            var db = new SqlConnection(ConnectionString);
            try { await db.OpenAsync(); return db; }
            catch (SqlException e) when (attempt < 8 && Transient.Contains(e.Number))
            {
                await db.DisposeAsync();
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, 2 * attempt)));
            }
        }
    }

    public static ApiException Bad(string message) => new(400, message);
    public static ApiException Forbidden(string message = "لا تملك صلاحية هذه العملية.") => new(403, message);
    public static ApiException NotFound(string message) => new(404, message);

    public static string Clean(string? s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();

    /// <summary>توحيد الكتابة العربية للمطابقة: الهمزات، التاء المربوطة، الألف المقصورة، التشكيل، التطويل.</summary>
    public static string Normalize(string? s)
    {
        var t = Clean(s);
        t = Regex.Replace(t, "[ً-ْـ]", "");
        t = Regex.Replace(t, "[أإآٱ]", "ا").Replace('ة', 'ه').Replace('ى', 'ي');
        return t;
    }

    /// <summary>المستخدم الحالي يُقرأ من قاعدة البيانات في كل طلب، فيسري التعطيل وتغيير الأدوار فوراً.</summary>
    public static async Task<Session> Me(HttpContext ctx, SqlConnection db, params string[] roles)
    {
        var id = int.TryParse(ctx.User.FindFirst("uid")?.Value, out var v) ? v : 0;
        using var g = await db.QueryMultipleAsync(
            "SELECT Id AS UserId, DisplayName, Email, EmployeeId, MustChangePassword FROM dbo.Users WHERE Id = @id AND IsActive = 1; " +
            "SELECT RoleCode FROM dbo.UserRoles WHERE UserId = @id", new { id });
        var me = await g.ReadSingleOrDefaultAsync<Session>() ?? throw new ApiException(401, "انتهت الجلسة. سجّل الدخول من جديد.");
        me.Roles = (await g.ReadAsync<string>()).ToList();
        if (roles.Length > 0 && !me.Has(roles)) throw Forbidden();
        return me;
    }

    /// <summary>
    /// الموظفون الذين يقع سجلهم في نطاق المستخدم (BR-ROL-02): هو نفسه، ومن تحته في التسلسل الإداري،
    /// ومن هم تحت من فوّضه في فترة التفويض. والنائب يرى قطاعه، ومن يرى الكل يرى الكل.
    /// </summary>
    public static async Task<HashSet<int>> Scope(SqlConnection db, Session me, IDbTransaction? tx = null)
    {
        if (me.SeesAll)
            return (await db.QueryAsync<int>("SELECT Id FROM dbo.Employees", transaction: tx)).ToHashSet();
        var roots = new List<int>();
        if (me.EmployeeId is int self)
        {
            roots.Add(self);
            roots.AddRange(await db.QueryAsync<int>(
                "SELECT FromEmployeeId FROM dbo.Delegations WHERE ToEmployeeId = @self AND IsCancelled = 0 AND @today BETWEEN StartDate AND EndDate",
                new { self, today = AppClock.Today.ToDateTime(TimeOnly.MinValue) }, tx));
        }
        var ids = new HashSet<int>();
        if (roots.Count > 0)
            ids.UnionWith(await db.QueryAsync<int>(@"WITH t AS (
  SELECT Id FROM dbo.Employees WHERE Id IN @roots
  UNION ALL SELECT e.Id FROM dbo.Employees e JOIN t ON e.ManagerId = t.Id)
SELECT Id FROM t OPTION (MAXRECURSION 50)", new { roots }, tx));
        if (me.Has("deputy") && me.EmployeeId is int dep)
            ids.UnionWith(await db.QueryAsync<int>(
                "SELECT Id FROM dbo.Employees WHERE SectorId = (SELECT SectorId FROM dbo.Employees WHERE Id = @dep) OR ExecDeptId IN (SELECT Id FROM dbo.ExecDepts WHERE SectorId = (SELECT SectorId FROM dbo.Employees WHERE Id = @dep))",
                new { dep }, tx));
        return ids;
    }

    /// <summary>من ينوب عنهم المستخدم الآن: نفسه ومن فوّضه تفويضاً سارياً.</summary>
    public static async Task<List<int>> ActingFor(SqlConnection db, Session me, IDbTransaction? tx = null)
    {
        if (me.EmployeeId is not int self) return [];
        var list = new List<int> { self };
        list.AddRange(await db.QueryAsync<int>(
            "SELECT FromEmployeeId FROM dbo.Delegations WHERE ToEmployeeId = @self AND IsCancelled = 0 AND @today BETWEEN StartDate AND EndDate",
            new { self, today = AppClock.Today.ToDateTime(TimeOnly.MinValue) }, tx));
        return list;
    }

    /// <summary>يسجّل الإجراء في سجل التدقيق غير القابل للتعديل (NFR-06).</summary>
    public static Task Audit(SqlConnection db, IDbTransaction? tx, Session? me, string action, string entity, object entityId,
        string target = "", object? before = null, object? after = null, string reason = "", int? execDeptId = null) =>
        db.ExecuteAsync(
            "INSERT INTO dbo.AuditLog (UserId, UserName, Action, Entity, EntityId, Target, [Before], [After], Reason, ExecDeptId) VALUES (@uid, @name, @action, @entity, @eid, @target, @before, @after, @reason, @e)",
            new
            {
                uid = me?.UserId, name = me?.DisplayName ?? "النظام", action, entity, eid = entityId.ToString() ?? "",
                target = target.Length > 400 ? target[..400] : target,
                before = before is null ? null : before as string ?? JsonSerializer.Serialize(before, Json),
                after = after is null ? null : after as string ?? JsonSerializer.Serialize(after, Json),
                reason, e = execDeptId,
            }, tx);
}

/// <summary>أيام العمل: من الأحد إلى الخميس عدا العطل الرسمية المضبوطة في الإعدادات (NFR-02).</summary>
public static class WorkDays
{
    public static bool IsWorkDay(DateOnly d, ISet<DateOnly> holidays) =>
        d.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday) && !holidays.Contains(d);

    /// <summary>التاريخ بعد عدد من أيام العمل (اليوم الأول هو يوم العمل التالي للبداية).</summary>
    public static DateOnly Add(DateOnly start, int days, ISet<DateOnly> holidays)
    {
        var d = start;
        var n = 0;
        while (n < days) { d = d.AddDays(1); if (IsWorkDay(d, holidays)) n++; }
        return d;
    }

    /// <summary>عدد أيام العمل المنقضية بعد البداية حتى اليوم المعطى (شاملاً اليوم).</summary>
    public static int Between(DateOnly start, DateOnly end, ISet<DateOnly> holidays)
    {
        var n = 0;
        for (var d = start.AddDays(1); d <= end; d = d.AddDays(1)) if (IsWorkDay(d, holidays)) n++;
        return n;
    }

    public static async Task<HashSet<DateOnly>> Holidays(SqlConnection db, IDbTransaction? tx = null) =>
        (await db.QueryAsync<DateTime>("SELECT [Date] FROM dbo.Holidays", transaction: tx)).Select(DateOnly.FromDateTime).ToHashSet();

}

/// <summary>ساعة النظام. الاختبارات تثبّت الوقت لمحاكاة المهل (مثل انقضاء أيام الموافقة).</summary>
public static class AppClock
{
    public static DateTime? FixedUtc { get; set; }
    public static DateTime UtcNow => FixedUtc ?? DateTime.UtcNow;
    /// <summary>اليوم بتوقيت الرياض.</summary>
    public static DateOnly Today => DateOnly.FromDateTime(UtcNow.AddHours(3));
}
