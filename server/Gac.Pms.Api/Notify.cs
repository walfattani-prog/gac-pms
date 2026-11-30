using System.Data;
using System.Net;
using System.Net.Mail;
using System.Text;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>
/// الإشعارات (القسم 7.2): تُنشأ داخل النظام من قوالب قابلة للتعديل، وتُرسل بالبريد إن ضُبط البريد الصادر.
/// مفتاح منع التكرار يضمن ألا يصل التذكير نفسه مرتين.
/// </summary>
public static class Notify
{
    public static async Task Send(SqlConnection db, IDbTransaction? tx, string code, int employeeId, int? recordId, Dictionary<string, string> vars, string? dedup = null)
    {
        var t = await db.QuerySingleOrDefaultAsync<(string Title, string Body)>("SELECT Title, Body FROM dbo.NotificationTemplates WHERE Code = @code", new { code }, tx);
        if (t.Title is null) return;
        string Fill(string s) => vars.Aggregate(s, (acc, kv) => acc.Replace("{" + kv.Key + "}", kv.Value));
        if (dedup is not null && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Notifications WHERE DedupKey = @dedup", new { dedup }, tx) > 0) return;
        await db.ExecuteAsync("INSERT INTO dbo.Notifications (EmployeeId, Code, Title, Body, CycleEmployeeId, DedupKey, CreatedAt) VALUES (@employeeId, @code, @title, @body, @recordId, @dedup, @now)",
            new { employeeId, code, title = Fill(t.Title), body = Fill(t.Body), recordId, dedup, now = AppClock.UtcNow }, tx);
    }

    /// <summary>إشعار مرتبط بسجل تخطيط، بمتغيراته المعتادة (اسم الموظف، الدورة، المهلة).</summary>
    public static async Task Planning(SqlConnection db, IDbTransaction? tx, string code, RecordRow r, int? to, Dictionary<string, string>? extra = null, string? dedup = null)
    {
        if (to is not int recipient) return;
        var info = await db.QuerySingleAsync<(string Employee, string Cycle, int Days)>(
            "SELECT e.FullName, c.Name, s.ConsentDays FROM dbo.Employees e, dbo.Cycles c JOIN dbo.CycleSettings s ON s.CycleId = c.Id WHERE e.Id = @emp AND c.Id = @cyc",
            new { emp = r.EmployeeId, cyc = r.CycleId }, tx);
        var vars = new Dictionary<string, string> { ["employee"] = info.Employee, ["cycle"] = info.Cycle, ["days"] = info.Days.ToString() };
        foreach (var kv in extra ?? []) vars[kv.Key] = kv.Value;
        await Send(db, tx, code, recipient, r.Id, vars, dedup);
    }

    /// <summary>
    /// إشعار المدير المباشر للسجل، ومعه من فوّضه المدير خلال فترة التفويض، حتى لا يفوت المفوَّضَ إليه ما يصل للمدير.
    /// </summary>
    public static async Task ToManager(SqlConnection db, IDbTransaction? tx, string code, RecordRow r, Dictionary<string, string>? extra = null, string? dedup = null)
    {
        if (r.ManagerId is not int m) return;
        await Planning(db, tx, code, r, m, extra, dedup);
        var delegates = await db.QueryAsync<int>(
            "SELECT DISTINCT ToEmployeeId FROM dbo.Delegations WHERE FromEmployeeId = @m AND IsCancelled = 0 AND @today BETWEEN StartDate AND EndDate",
            new { m, today = AppClock.Today.ToDateTime(TimeOnly.MinValue) }, tx);
        foreach (var d in delegates)
            await Planning(db, tx, code, r, d, extra, dedup is null ? null : $"{dedup}-d{d}");
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/notifications", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            if (me.EmployeeId is null) return Results.Ok(Array.Empty<object>());
            return Results.Ok(await db.QueryAsync("SELECT TOP 100 Id, Code, Title, Body, CycleEmployeeId, CreatedAt, ReadAt FROM dbo.Notifications WHERE EmployeeId = @e ORDER BY Id DESC", new { e = me.EmployeeId }));
        });
        api.MapPost("/notifications/read", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            await db.ExecuteAsync("UPDATE dbo.Notifications SET ReadAt = SYSUTCDATETIME() WHERE EmployeeId = @e AND ReadAt IS NULL", new { e = me.EmployeeId });
            return Results.NoContent();
        });
    }
}

/// <summary>البريد الصادر عبر SMTP (Mail:Host و Mail:From). لا يُرسل شيء ما لم يُضبط.</summary>
public sealed class Mailer(IConfiguration cfg)
{
    private string Host => cfg["Mail:Host"] ?? "";
    private string From => cfg["Mail:From"] ?? "";
    public bool Configured => Host != "" && From != "";

    public async Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        using var client = new SmtpClient(Host, cfg.GetValue<int?>("Mail:Port") ?? 587) { EnableSsl = cfg.GetValue<bool?>("Mail:Ssl") ?? true };
        var user = cfg["Mail:User"] ?? "";
        if (user != "") client.Credentials = new NetworkCredential(user, cfg["Mail:Password"] ?? "");
        var html = $"<div dir=\"rtl\" style=\"font-family:Tahoma,Arial;font-size:14px\"><p>{WebUtility.HtmlEncode(body)}</p><p style=\"color:#647680\">نظام الأداء السنوي — الهيئة العامة للمنافسة</p></div>";
        using var msg = new MailMessage { From = new MailAddress(From, cfg["Mail:FromName"] ?? "نظام الأداء السنوي"), Subject = subject, Body = html, IsBodyHtml = true, BodyEncoding = Encoding.UTF8, SubjectEncoding = Encoding.UTF8 };
        msg.To.Add(to);
        await client.SendMailAsync(msg, ct);
    }
}
