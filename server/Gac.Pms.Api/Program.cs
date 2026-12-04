using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Dapper;
using Gac.Pms.Api;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using static Gac.Pms.Api.Core;

// نظام الأداء السنوي — الخادم. كل البيانات والإعدادات في قاعدة البيانات، وإعدادات التشغيل من متغيرات البيئة.
var builder = WebApplication.CreateBuilder(args);

var cs = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(cs)) throw new InvalidOperationException("ConnectionStrings:Default is required.");
var jwtKey = builder.Configuration["Jwt:Key"] ?? "";
if (jwtKey.Length < 32) throw new InvalidOperationException("Jwt:Key must be at least 32 characters.");
var jwtHours = builder.Configuration.GetValue<int?>("Jwt:Hours") ?? 10;
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = false, ValidateAudience = false, ValidateLifetime = true, ValidateIssuerSigningKey = true,
        IssuerSigningKey = signingKey, ClockSkew = TimeSpan.FromMinutes(1),
    };
});
builder.Services.AddAuthorization();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase);
var loginPerMinute = builder.Configuration.GetValue<int?>("Security:LoginPerMinute") ?? 20;
builder.Services.AddRateLimiter(o =>
{
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = loginPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.OnRejected = async (c, token) =>
    {
        c.HttpContext.Response.StatusCode = 429;
        await c.HttpContext.Response.WriteAsJsonAsync(new { message = "محاولات دخول كثيرة. انتظر دقيقة ثم أعد المحاولة." }, token);
    };
});
LoginGuard.MaxFailures = builder.Configuration.GetValue<int?>("Security:MaxFailures") ?? 5;
LoginGuard.Window = TimeSpan.FromMinutes(builder.Configuration.GetValue<int?>("Security:LockMinutes") ?? 15);
builder.Services.AddSingleton<Mailer>();
builder.Services.AddHostedService<Jobs>();
builder.Services.AddResponseCompression(o => { o.EnableForHttps = true; });

var app = builder.Build();
Core.ConnectionString = cs;
await DbInit.Run(app.Configuration, app.Logger);

app.Use(async (ctx, next) =>
{
    try { await next(ctx); }
    catch (RuleException e) when (!ctx.Response.HasStarted)
    {
        ctx.Response.StatusCode = e.Status;
        await ctx.Response.WriteAsJsonAsync(new { message = e.Message, issues = e.Issues });
    }
    catch (ApiException e) when (!ctx.Response.HasStarted)
    {
        ctx.Response.StatusCode = e.Status;
        await ctx.Response.WriteAsJsonAsync(new { message = e.Message });
    }
});

var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, ForwardLimit = 1 };
forwarded.KnownNetworks.Clear(); forwarded.KnownProxies.Clear();
app.UseForwardedHeaders(forwarded);
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src 'self' https://fonts.gstatic.com; img-src 'self' data: blob:; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    if (ctx.Request.Path.StartsWithSegments("/api")) h["Cache-Control"] = "no-store";
    await next(ctx);
});
app.UseResponseCompression();
app.UseRateLimiter();
app.UseDefaultFiles();
Action<Microsoft.AspNetCore.StaticFiles.StaticFileResponseContext> noCache = c => { c.Context.Response.Headers.CacheControl = "no-cache"; };
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = noCache });
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/health", async () =>
{
    await using var db = await Open();
    return new { ok = await db.ExecuteScalarAsync<int>("SELECT 1") == 1 };
});

app.MapPost("/api/auth/login", async (LoginReq r) =>
{
    const string wrong = "البريد الإلكتروني أو كلمة المرور غير صحيحة.";
    var email = (r.Email ?? "").Trim().ToLowerInvariant();
    LoginGuard.ThrowIfLocked(email);
    await using var db = await Open();
    var user = await db.QuerySingleOrDefaultAsync<(int Id, string? PasswordHash, bool IsActive)>("SELECT Id, PasswordHash, IsActive FROM dbo.Users WHERE Email = @email", new { email });
    if (user.Id == 0 || !Passwords.Verify(r.Password ?? "", user.PasswordHash)) { LoginGuard.Failed(email); throw new ApiException(401, wrong); }
    LoginGuard.Succeeded(email);
    if (!user.IsActive) throw new ApiException(401, "هذا الحساب معطَّل. راجع مدير النظام.");
    var token = new JwtSecurityToken(claims: [new Claim("uid", user.Id.ToString())], expires: DateTime.UtcNow.AddHours(jwtHours),
        signingCredentials: new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256));
    return new { token = new JwtSecurityTokenHandler().WriteToken(token) };
}).RequireRateLimiting("login");

var api = app.MapGroup("/api").RequireAuthorization();

api.MapPost("/auth/password", async (HttpContext ctx, PasswordReq r) =>
{
    await using var db = await Open();
    var me = await Me(ctx, db);
    var hash = await db.ExecuteScalarAsync<string?>("SELECT PasswordHash FROM dbo.Users WHERE Id = @id", new { id = me.UserId });
    if (!Passwords.Verify(r.Current ?? "", hash)) throw Bad("كلمة المرور الحالية غير صحيحة.");
    if ((r.Next ?? "").Length < 8) throw Bad("كلمة المرور الجديدة ثمانية أحرف على الأقل.");
    if (r.Next == r.Current) throw Bad("اختر كلمة مرور مختلفة عن الحالية.");
    await db.ExecuteAsync("UPDATE dbo.Users SET PasswordHash = @h, MustChangePassword = 0 WHERE Id = @id", new { h = Passwords.Hash(r.Next!), id = me.UserId });
    await Audit(db, null, me, "تغيير كلمة المرور", "user", me.UserId);
    return Results.NoContent();
});

// بيانات البدء: المستخدم وملفه، والهيكل، والقوائم والمقاييس، والدورات، وعدد الإشعارات غير المقروءة
api.MapGet("/bootstrap", async (HttpContext ctx) =>
{
    await using var db = await Open();
    var me = await Me(ctx, db);
    using var g = await db.QueryMultipleAsync(@"
SELECT TOP 1 Id, Name FROM dbo.Sectors ORDER BY Id;
SELECT Id, SectorId, Name, ShortName, SortOrder FROM dbo.ExecDepts ORDER BY SortOrder;
SELECT Id, ExecDeptId, Name, IsActive, SortOrder FROM dbo.Departments ORDER BY ExecDeptId, SortOrder, Id;
SELECT Code, Name, Description, SortOrder FROM dbo.Roles ORDER BY SortOrder;
SELECT ListCode, Code, Name, SortOrder FROM dbo.ListItems WHERE IsActive = 1 ORDER BY ListCode, SortOrder;
SELECT ScaleCode, [Level], Name, Description FROM dbo.ScaleLabels ORDER BY ScaleCode, [Level];
SELECT Stage, Code, Name, Owner, SortOrder FROM dbo.WfStates ORDER BY Stage, SortOrder;
SELECT Id, [Year], Name, StartDate, EndDate, [Status], IsArchive, LaunchedAt FROM dbo.Cycles ORDER BY [Year] DESC;
SELECT COUNT(*) FROM dbo.Notifications WHERE EmployeeId = @e AND ReadAt IS NULL;
SELECT e.Id, e.EmployeeNo, e.FullName, e.JobTitle, e.ExecDeptId, e.DepartmentId, e.ManagerId FROM dbo.Employees e WHERE e.Id = @e;
SELECT COUNT(*) FROM dbo.Employees WHERE ManagerId = @e AND IsActive = 1;
SELECT COUNT(*) FROM dbo.Employees x JOIN dbo.Employees y ON y.ManagerId = x.Id WHERE x.ManagerId = @e AND y.IsActive = 1;
SELECT COUNT(*) FROM dbo.CalUnitTeam WHERE UserId = @u;
SELECT COUNT(*) FROM dbo.GrievanceCommittee WHERE UserId = @u;
SELECT COUNT(*) FROM dbo.ManagerTasks WHERE AssigneeId = @e AND DoneAt IS NULL;",
        new { e = me.EmployeeId ?? 0, u = me.UserId });
    return Results.Ok(new
    {
        me = new { me.UserId, me.DisplayName, me.Email, me.EmployeeId, me.Roles, me.MustChangePassword, seesAll = me.SeesAll },
        sector = await g.ReadSingleAsync(),
        execDepts = await g.ReadAsync<ExecDeptRow>(),
        departments = await g.ReadAsync<DepartmentRow>(),
        roles = await g.ReadAsync(),
        lists = await g.ReadAsync(),
        scales = await g.ReadAsync(),
        states = await g.ReadAsync(),
        cycles = await g.ReadAsync<CycleRow>(),
        unread = await g.ReadSingleAsync<int>(),
        employee = await g.ReadSingleOrDefaultAsync(),
        directReports = await g.ReadSingleAsync<int>(),
        nextLevelReports = await g.ReadSingleAsync<int>(),
        calibrationUnits = await g.ReadSingleAsync<int>(),
        grievanceCommittee = await g.ReadSingleAsync<int>(),
        openTasks = await g.ReadSingleAsync<int>(),
    });
});

// تشغيل المهام الدورية يدوياً (الاعتماد بانقضاء المهلة والتذكيرات)
api.MapPost("/jobs/run", async (HttpContext ctx, Mailer mailer) =>
{
    await using var db = await Open();
    await Me(ctx, db, "admin");
    return Results.Ok(await Jobs.RunOnce(mailer));
});

Org.Map(api);
Import.Map(api);
Cycles.Map(api);
Planning.Map(api);
Changes.Map(api);
Midyear.Map(api);
LowPerf.Map(api);
Yearend.Map(api);
Calibration.Map(api);
Release.Map(api);
Grievance.Map(api);
CycleApprovals.Map(api);
SpecialCases.Map(api);
Reports.Map(api);
Notify.Map(api);

app.Map("/api/{**rest}", () => Results.NotFound(new { message = "المسار غير موجود." }));
app.MapFallbackToFile("index.html", new StaticFileOptions { OnPrepareResponse = noCache });

app.Run();

public partial class Program { }
