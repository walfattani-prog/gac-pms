using System.Data;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>الهيكل والأشخاص: الإدارات، الدرجات، العطل، الموظفون، الحسابات والأدوار، التفويض، سجل التدقيق.</summary>
public static class Org
{
    public const string EmployeeSelect = @"SELECT e.Id, e.EmployeeNo, e.FullName, e.Email, e.JobTitle, e.GradeCode, e.SectorId, e.ExecDeptId, e.DepartmentId, e.ManagerId, e.HireDate,
 e.ServiceStatus, e.IsPlaceholder, e.IsActive, CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Users u WHERE u.EmployeeId = e.Id) THEN 1 ELSE 0 END AS BIT) AS HasAccount FROM dbo.Employees e";

    public static void Map(RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- الإدارات (Azure هو المرجع، ويضيف مدير النظام ما ينقص)
        api.MapPost("/departments", (HttpContext ctx, DepartmentReq r) => SaveDepartment(ctx, null, r));
        api.MapPut("/departments/{id:int}", (HttpContext ctx, int id, DepartmentReq r) => SaveDepartment(ctx, id, r));

        // ---------------------------------------------------------------- سلّم الدرجات (تُدخله الموارد البشرية — النقطة 13)
        api.MapGet("/grades", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            await Me(ctx, db);
            return await db.QueryAsync("SELECT Code, [Rank], Name, IsActive FROM dbo.Grades ORDER BY [Rank], Code");
        });
        api.MapPut("/grades", async (HttpContext ctx, List<GradeReq> rows) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "admin", "specialist");
            if (rows.Select(r => Clean(r.Code)).Distinct().Count() != rows.Count) throw Bad("رمز الدرجة مكرر.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var before = await db.QueryAsync("SELECT Code, [Rank], Name, IsActive FROM dbo.Grades", transaction: tx);
            foreach (var r in rows)
            {
                var code = Clean(r.Code);
                if (code == "" || code.Length > 40) throw Bad("رمز الدرجة غير صحيح.");
                await db.ExecuteAsync(@"MERGE dbo.Grades AS t USING (SELECT @code AS Code) AS s ON t.Code = s.Code
 WHEN MATCHED THEN UPDATE SET [Rank] = @rank, Name = @name, IsActive = @active
 WHEN NOT MATCHED THEN INSERT (Code, [Rank], Name, IsActive) VALUES (@code, @rank, @name, @active);",
                    new { code, rank = r.Rank, name = Clean(r.Name) == "" ? code : Clean(r.Name), active = r.IsActive ?? true }, tx);
            }
            await Audit(db, tx, me, "تحديث سلّم الدرجات", "grades", "", before: before, after: rows);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // ---------------------------------------------------------------- العطل الرسمية
        api.MapGet("/holidays", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            await Me(ctx, db);
            return await db.QueryAsync("SELECT [Date], Name FROM dbo.Holidays ORDER BY [Date]");
        });
        api.MapPut("/holidays/{year:int}", async (HttpContext ctx, int year, List<HolidayReq> rows) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "admin", "specialist");
            if (rows.Any(r => r.Date.Year != year)) throw Bad("كل التواريخ يجب أن تكون في السنة " + year + ".");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            await db.ExecuteAsync("DELETE FROM dbo.Holidays WHERE YEAR([Date]) = @year", new { year }, tx);
            foreach (var r in rows.DistinctBy(r => r.Date.Date))
                await db.ExecuteAsync("INSERT INTO dbo.Holidays ([Date], Name) VALUES (@d, @n)", new { d = r.Date.Date, n = Clean(r.Name) == "" ? "عطلة رسمية" : Clean(r.Name) }, tx);
            await Audit(db, tx, me, "تحديث العطل الرسمية", "holidays", year, after: rows);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // ---------------------------------------------------------------- الموظفون ضمن النطاق
        api.MapGet("/employees", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var scope = await Scope(db, me);
            var all = await db.QueryAsync<EmployeeRow>(EmployeeSelect + " ORDER BY e.ExecDeptId, e.FullName");
            return all.Where(e => me.SeesAll || scope.Contains(e.Id));
        });

        // ---------------------------------------------------------------- الحسابات والأدوار
        api.MapGet("/users", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            await Me(ctx, db, "admin");
            var users = (await db.QueryAsync<UserListRow>("SELECT u.Id, u.Email, u.DisplayName, u.EmployeeId, u.IsActive, u.MustChangePassword, e.EmployeeNo FROM dbo.Users u LEFT JOIN dbo.Employees e ON e.Id = u.EmployeeId ORDER BY u.Id")).ToList();
            var roles = (await db.QueryAsync<(int UserId, string RoleCode)>("SELECT UserId, RoleCode FROM dbo.UserRoles")).ToLookup(x => x.UserId, x => x.RoleCode);
            foreach (var u in users) u.Roles = roles[u.Id].ToList();
            return users;
        });
        api.MapPost("/users", (HttpContext ctx, UserReq r) => SaveUser(ctx, null, r));
        api.MapPut("/users/{id:int}", (HttpContext ctx, int id, UserReq r) => SaveUser(ctx, id, r));

        // إنشاء حسابات لموظفين بلا حساب بكلمة مرور مؤقتة يغيّرونها عند أول دخول (النقطة 27)
        api.MapPost("/users/bulk", async (HttpContext ctx, BulkAccountsReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "admin");
            var password = r.Password ?? "";
            if (password.Length < 8) throw Bad("كلمة المرور المؤقتة ثمانية أحرف على الأقل.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var candidates = (await db.QueryAsync<(int Id, string Email, string FullName)>(
                "SELECT e.Id, e.Email, e.FullName FROM dbo.Employees e WHERE e.IsActive = 1 AND e.IsPlaceholder = 0 AND e.Email <> N'' AND NOT EXISTS (SELECT 1 FROM dbo.Users u WHERE u.EmployeeId = e.Id OR u.Email = e.Email)",
                transaction: tx)).Where(c => r.EmployeeIds is null || r.EmployeeIds.Contains(c.Id)).ToList();
            var hash = Passwords.Hash(password);
            foreach (var c in candidates)
                await db.ExecuteAsync("INSERT INTO dbo.Users (Email, DisplayName, PasswordHash, EmployeeId, MustChangePassword) VALUES (@email, @name, @hash, @id, 1)",
                    new { email = c.Email.ToLowerInvariant(), name = c.FullName, hash, id = c.Id }, tx);
            await Audit(db, tx, me, "إنشاء حسابات للموظفين", "users", "", $"{candidates.Count} حساب", after: candidates.Select(c => c.Email));
            await tx.CommitAsync();
            return Results.Ok(new { created = candidates.Count });
        });

        // ---------------------------------------------------------------- التفويض المؤقت (BR-ROL-05)
        api.MapGet("/delegations", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var sql = @"SELECT d.Id, d.FromEmployeeId, f.FullName AS FromName, d.ToEmployeeId, t.FullName AS ToName, d.StartDate, d.EndDate, d.Reason, d.IsCancelled, d.CreatedAt
 FROM dbo.Delegations d JOIN dbo.Employees f ON f.Id = d.FromEmployeeId JOIN dbo.Employees t ON t.Id = d.ToEmployeeId";
            return me.Has("admin")
                ? await db.QueryAsync(sql + " ORDER BY d.Id DESC")
                : await db.QueryAsync(sql + " WHERE d.FromEmployeeId = @e OR d.ToEmployeeId = @e ORDER BY d.Id DESC", new { e = me.EmployeeId ?? 0 });
        });
        api.MapPost("/delegations", async (HttpContext ctx, DelegationReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            // يفوّض المدير عن نفسه، ويفوّض مدير النظام عن أي موظف
            if (!me.Has("admin") && me.EmployeeId != r.FromEmployeeId) throw Forbidden("تفوّض عن نفسك فقط.");
            if (r.FromEmployeeId == r.ToEmployeeId) throw Bad("لا يفوّض الموظف نفسه.");
            if (r.EndDate.Date < r.StartDate.Date) throw Bad("تاريخ النهاية قبل البداية.");
            if ((r.EndDate - r.StartDate).TotalDays > 180) throw Bad("مدة التفويض لا تتجاوز 180 يوماً.");
            var reason = Clean(r.Reason);
            if (reason == "") throw Bad("اكتب سبب التفويض.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Employees WHERE Id IN (@a, @b) AND IsActive = 1", new { a = r.FromEmployeeId, b = r.ToEmployeeId }, tx) != 2)
                throw Bad("الموظف غير موجود.");
            var id = await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.Delegations (FromEmployeeId, ToEmployeeId, StartDate, EndDate, Reason, CreatedBy) OUTPUT INSERTED.Id
 VALUES (@f, @t, @s, @e, @reason, @u)", new { f = r.FromEmployeeId, t = r.ToEmployeeId, s = r.StartDate.Date, e = r.EndDate.Date, reason, u = me.UserId }, tx);
            await Audit(db, tx, me, "تفويض صلاحيات", "delegation", id, after: r, reason: reason);
            await tx.CommitAsync();
            return Results.Ok(new { id });
        });
        api.MapPost("/delegations/{id:int}/cancel", async (HttpContext ctx, int id) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db);
            var from = await db.ExecuteScalarAsync<int?>("SELECT FromEmployeeId FROM dbo.Delegations WHERE Id = @id", new { id }) ?? throw NotFound("التفويض غير موجود.");
            if (!me.Has("admin") && me.EmployeeId != from) throw Forbidden();
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            await db.ExecuteAsync("UPDATE dbo.Delegations SET IsCancelled = 1 WHERE Id = @id", new { id }, tx);
            await Audit(db, tx, me, "إلغاء تفويض", "delegation", id);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // ---------------------------------------------------------------- سجل التدقيق (NFR-06)
        api.MapGet("/audit", async (HttpContext ctx, string? entity, string? entityId) =>
        {
            await using var db = await Open();
            await Me(ctx, db, "admin", "specialist");
            return await db.QueryAsync(@"SELECT TOP 500 Id, At, UserName, Action, Entity, EntityId, Target, [Before], [After], Reason FROM dbo.AuditLog
 WHERE (@entity IS NULL OR Entity = @entity) AND (@entityId IS NULL OR EntityId = @entityId) ORDER BY Id DESC", new { entity, entityId });
        });
    }

    public sealed class UserListRow
    {
        public int Id { get; set; }
        public string Email { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public int? EmployeeId { get; set; }
        public string? EmployeeNo { get; set; }
        public bool IsActive { get; set; }
        public bool MustChangePassword { get; set; }
        public List<string> Roles { get; set; } = [];
    }

    private static async Task<DepartmentRow> SaveDepartment(HttpContext ctx, int? id, DepartmentReq r)
    {
        await using var db = await Open();
        var me = await Me(ctx, db, "admin");
        var name = Clean(r.Name);
        if (name == "" || name.Length > 200) throw Bad("اسم الإدارة غير صحيح.");
        await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ExecDepts WHERE Id = @e", new { e = r.ExecDeptId }, tx) == 0) throw Bad("الإدارة التنفيذية غير موجودة.");
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Departments WHERE ExecDeptId = @e AND Name = @name AND Id <> @id", new { e = r.ExecDeptId, name, id = id ?? 0 }, tx) > 0)
            throw Bad("توجد إدارة بهذا الاسم تحت الإدارة التنفيذية نفسها.");
        int rowId;
        if (id is null)
        {
            rowId = await db.ExecuteScalarAsync<int>("INSERT INTO dbo.Departments (ExecDeptId, Name, SortOrder) OUTPUT INSERTED.Id SELECT @e, @name, COUNT(*) + 1 FROM dbo.Departments WHERE ExecDeptId = @e",
                new { e = r.ExecDeptId, name }, tx);
            await Audit(db, tx, me, "إضافة إدارة", "department", rowId, name, execDeptId: r.ExecDeptId);
        }
        else
        {
            var old = await db.QuerySingleOrDefaultAsync<DepartmentRow>("SELECT Id, ExecDeptId, Name, IsActive, SortOrder FROM dbo.Departments WHERE Id = @id", new { id }, tx) ?? throw NotFound("الإدارة غير موجودة.");
            await db.ExecuteAsync("UPDATE dbo.Departments SET Name = @name, IsActive = @active WHERE Id = @id", new { id, name, active = r.IsActive ?? old.IsActive }, tx);
            await Audit(db, tx, me, "تعديل إدارة", "department", id, name, before: old, after: new { name, isActive = r.IsActive ?? old.IsActive }, execDeptId: old.ExecDeptId);
            rowId = old.Id;
        }
        var row = await db.QuerySingleAsync<DepartmentRow>("SELECT Id, ExecDeptId, Name, IsActive, SortOrder FROM dbo.Departments WHERE Id = @rowId", new { rowId }, tx);
        await tx.CommitAsync();
        return row;
    }

    private static async Task<IResult> SaveUser(HttpContext ctx, int? id, UserReq r)
    {
        await using var db = await Open();
        var me = await Me(ctx, db, "admin");
        var email = (r.Email ?? "").Trim().ToLowerInvariant();
        var name = Clean(r.DisplayName);
        if (email.Length > 256 || !Regex.IsMatch(email, @"^[^\s@]+@[^\s@]+\.[^\s@]+$")) throw Bad("البريد الإلكتروني غير صحيح.");
        if (name == "" || name.Length > 200) throw Bad("اكتب اسم المستخدم.");
        var roles = (r.Roles ?? []).Distinct().ToList();
        var password = string.IsNullOrEmpty(r.Password) ? null : r.Password;
        if (id is null && (password is null || password.Length < 8)) throw Bad("كلمة المرور المؤقتة ثمانية أحرف على الأقل.");
        if (password is not null && password.Length < 8) throw Bad("كلمة المرور ثمانية أحرف على الأقل.");
        var active = r.IsActive ?? true;

        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var known = (await db.QueryAsync<string>("SELECT Code FROM dbo.Roles", transaction: tx)).ToHashSet();
        if (roles.Any(x => !known.Contains(x))) throw Bad("دور غير معروف.");
        var uid = id ?? 0;
        if (id is not null && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE Id = @uid", new { uid }, tx) == 0) throw NotFound("المستخدم غير موجود.");
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE Email = @email AND Id <> @uid", new { email, uid }, tx) > 0) throw Bad("هذا البريد مسجَّل لحساب آخر.");
        if (r.EmployeeId is int emp)
        {
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Employees WHERE Id = @emp", new { emp }, tx) == 0) throw Bad("الملف الوظيفي غير موجود.");
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE EmployeeId = @emp AND Id <> @uid", new { emp, uid }, tx) > 0) throw Bad("هذا الموظف مرتبط بحساب آخر.");
        }
        var keepsAdmin = roles.Contains("admin") && active;
        if (!keepsAdmin && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.UserRoles ur JOIN dbo.Users u ON u.Id = ur.UserId WHERE ur.RoleCode = 'admin' AND u.IsActive = 1 AND u.Id <> @uid", new { uid }, tx) == 0)
            throw Bad("يجب أن يبقى مدير نظام واحد فعّال على الأقل.");
        if (uid == me.UserId && !active) throw Bad("لا تستطيع تعطيل حسابك.");

        var hash = password is null ? null : Passwords.Hash(password);
        object? before = null;
        if (id is null)
            uid = await db.ExecuteScalarAsync<int>("INSERT INTO dbo.Users (Email, DisplayName, PasswordHash, EmployeeId, IsActive, MustChangePassword) OUTPUT INSERTED.Id VALUES (@email, @name, @hash, @emp, @active, @must)",
                new { email, name, hash, emp = r.EmployeeId, active, must = r.MustChangePassword ?? true }, tx);
        else
        {
            before = new
            {
                user = await db.QuerySingleAsync("SELECT Email, DisplayName, EmployeeId, IsActive FROM dbo.Users WHERE Id = @uid", new { uid }, tx),
                roles = await db.QueryAsync<string>("SELECT RoleCode FROM dbo.UserRoles WHERE UserId = @uid", new { uid }, tx),
            };
            await db.ExecuteAsync(@"UPDATE dbo.Users SET Email = @email, DisplayName = @name, EmployeeId = @emp, IsActive = @active, PasswordHash = COALESCE(@hash, PasswordHash),
 MustChangePassword = CASE WHEN @hash IS NULL THEN MustChangePassword ELSE @must END WHERE Id = @uid",
                new { email, name, emp = r.EmployeeId, active, hash, must = r.MustChangePassword ?? true, uid }, tx);
            await db.ExecuteAsync("DELETE FROM dbo.UserRoles WHERE UserId = @uid", new { uid }, tx);
        }
        foreach (var role in roles) await db.ExecuteAsync("INSERT INTO dbo.UserRoles (UserId, RoleCode) VALUES (@uid, @role)", new { uid, role }, tx);
        await Audit(db, tx, me, id is null ? "إضافة حساب" : "تعديل حساب", "user", uid, name, before, new { email, name, r.EmployeeId, active, roles, password = password is null ? null : "تغيّرت" });
        await tx.CommitAsync();
        return Results.Ok(new { id = uid });
    }
}
