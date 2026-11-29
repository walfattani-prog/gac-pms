using System.Data;
using System.Globalization;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>
/// استيراد الموظفين والإدارات من مصدرين بالرقم الوظيفي (مستند الخطة، البيانات والترحيل):
/// hr_file ملف الموارد البشرية — المرجع لبيانات الموظف (الاسم، المسمى، الدرجة، المدير، المباشرة، الحالة).
/// qpr تصدير المنصة الربعية من Azure — المرجع للإدارات التابعة وانتماء الموظف إليها.
/// المعاينة تعرض الفروق ولا تحفظ شيئاً؛ والتطبيق يُرفض بأي خطأ مانع (P1-07).
/// </summary>
public static class Import
{
    public sealed class Change { public string Field { get; set; } = ""; public string? Before { get; set; } public string? After { get; set; } }
    public sealed class RowPlan
    {
        public int RowNo { get; set; }
        public string EmployeeNo { get; set; } = "";
        public string FullName { get; set; } = "";
        public string Action { get; set; } = "same"; // new | update | same | error
        public List<Change> Changes { get; set; } = [];
        public List<string> Errors { get; set; } = [];
        public List<string> Warnings { get; set; } = [];
        internal int? Id;
        internal string? Email, JobTitle, Grade, Status, ManagerNo;
        internal int? ExecDeptId, SectorId; internal string? DeptName; internal DateTime? HireDate; internal bool Placeholder;
    }
    public sealed class Result
    {
        public string Source { get; set; } = "";
        public List<RowPlan> Rows { get; set; } = [];
        public List<string> DepartmentsToCreate { get; set; } = [];
        public List<string> GradesToCreate { get; set; } = [];
        public List<object> Missing { get; set; } = [];
        public object Summary => new
        {
            total = Rows.Count,
            @new = Rows.Count(r => r.Action == "new"),
            update = Rows.Count(r => r.Action == "update"),
            same = Rows.Count(r => r.Action == "same"),
            errors = Rows.Count(r => r.Errors.Count > 0),
            warnings = Rows.Count(r => r.Warnings.Count > 0),
            missing = Missing.Count,
        };
        public bool CanApply => Rows.Count > 0 && Rows.All(r => r.Errors.Count == 0);
    }

    private static readonly Dictionary<string, string> Statuses = new()
    {
        ["active"] = "active", ["نشط"] = "active", ["على راس العمل"] = "active", ["علي راس العمل"] = "active", ["فعال"] = "active",
        ["ended"] = "ended", ["منتهي"] = "ended", ["منتهيه خدمته"] = "ended", ["انتهت الخدمه"] = "ended",
        ["seconded_out"] = "seconded_out", ["معار"] = "seconded_out",
        ["seconded_in"] = "seconded_in", ["مستعار"] = "seconded_in",
        ["study"] = "study", ["متفرغ"] = "study", ["تفرغ"] = "study", ["متفرغ للدراسه"] = "study",
        ["trainee"] = "trainee", ["متدرب"] = "trainee",
        ["placeholder"] = "placeholder", ["دور مفترض"] = "placeholder",
    };

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/import/employees/preview", async (HttpContext ctx, ImportReq req) =>
        {
            await using var db = await Open();
            await Me(ctx, db, "admin", "specialist");
            return Results.Ok(Shape(await Plan(db, null, req)));
        });

        api.MapPost("/import/employees/apply", async (HttpContext ctx, ImportReq req) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "admin", "specialist");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var plan = await Plan(db, tx, req);
            if (!plan.CanApply) throw new ApiException(422, "في الملف أخطاء تمنع الحفظ. راجع تقرير الفروق وصحّح الملف ثم أعد المعاينة.");
            await Apply(db, tx, me, plan, req);
            await tx.CommitAsync();
            return Results.Ok(Shape(plan));
        });
    }

    private static object Shape(Result r) => new { r.Source, summary = r.Summary, canApply = r.CanApply, rows = r.Rows, r.DepartmentsToCreate, r.GradesToCreate, r.Missing };

    private static DateTime? ParseDate(string? s, out bool bad)
    {
        bad = false;
        var t = (s ?? "").Trim();
        if (t == "") return null;
        string[] formats = ["yyyy-MM-dd", "yyyy/MM/dd", "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.fffZ", "yyyy-MM-ddTHH:mm:ssZ"];
        if (DateTime.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AdjustToUniversal, out var d)) return d.Date;
        bad = true;
        return null;
    }

    public static async Task<Result> Plan(SqlConnection db, IDbTransaction? tx, ImportReq req)
    {
        var source = req.Source is "qpr" ? "qpr" : "hr_file";
        var rows = req.Rows ?? [];
        if (rows.Count == 0) throw Bad("الملف لا يحتوي صفوفاً.");
        if (rows.Count > 5000) throw Bad("الملف أكبر من المسموح (5000 صف).");
        var res = new Result { Source = source };

        var execDepts = (await db.QueryAsync<ExecDeptRow>("SELECT Id, SectorId, Name, ShortName, SortOrder FROM dbo.ExecDepts", transaction: tx)).ToList();
        var depts = (await db.QueryAsync<DepartmentRow>("SELECT Id, ExecDeptId, Name, IsActive, SortOrder FROM dbo.Departments", transaction: tx)).ToList();
        var grades = (await db.QueryAsync<string>("SELECT Code FROM dbo.Grades", transaction: tx)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existing = (await db.QueryAsync<EmployeeRow>(Org.EmployeeSelect, transaction: tx)).ToList();
        var byNo = existing.ToDictionary(e => e.EmployeeNo, StringComparer.OrdinalIgnoreCase);
        var deptName = depts.ToDictionary(d => d.Id, d => d.Name);

        int? ResolveExec(string? s)
        {
            var n = Normalize(s);
            if (n == "") return null;
            if (int.TryParse(n, out var id) && execDepts.Any(e => e.Id == id)) return id;
            return execDepts.FirstOrDefault(e => Normalize(e.Name) == n || Normalize(e.ShortName) == n || Normalize(e.Name).EndsWith(" " + n) || Normalize(e.Name).Contains(n))?.Id;
        }

        // الإدارات المرسلة صراحة من تصدير المنصة الربعية
        var newDepts = new HashSet<(int, string)>();
        if (source == "qpr")
            foreach (var d in req.Departments ?? [])
            {
                var e = ResolveExec(d.ExecDept);
                var name = Clean(d.Name);
                if (e is int ex && name != "" && !depts.Any(x => x.ExecDeptId == ex && Normalize(x.Name) == Normalize(name))) newDepts.Add((ex, name));
            }

        var fileNos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var p = new RowPlan { RowNo = row.RowNo, EmployeeNo = Clean(row.EmployeeNo), FullName = Clean(row.FullName) };
            res.Rows.Add(p);
            if (p.EmployeeNo == "") { p.Errors.Add("الرقم الوظيفي فارغ."); p.Action = "error"; continue; }
            if (!fileNos.Add(p.EmployeeNo)) { p.Errors.Add("الرقم الوظيفي مكرر في الملف."); p.Action = "error"; continue; }
            byNo.TryGetValue(p.EmployeeNo, out var cur);
            p.Id = cur?.Id;
            if (p.FullName == "" && cur is null) p.Errors.Add("اسم الموظف فارغ.");

            var statusKey = Normalize(row.Status);
            if (statusKey == "") p.Status = cur?.ServiceStatus ?? "active";
            else if (Statuses.TryGetValue(statusKey, out var st)) p.Status = st;
            else p.Errors.Add($"حالة الخدمة «{row.Status}» غير معروفة.");
            p.Placeholder = p.Status == "placeholder";
            if (p.Placeholder) p.Status = "active";

            var execText = Clean(row.ExecDept);
            if (execText != "")
            {
                p.ExecDeptId = ResolveExec(execText);
                if (p.ExecDeptId is null) p.Errors.Add($"الإدارة التنفيذية «{execText}» غير موجودة.");
            }
            else if (cur is not null) p.ExecDeptId = cur.ExecDeptId;
            else if (!p.Placeholder) p.Warnings.Add("بلا إدارة تنفيذية: يُسجَّل على مستوى القطاع.");
            p.SectorId = p.Placeholder ? null : 1;

            var dn = Clean(row.Department);
            if (dn != "" && p.ExecDeptId is int exd)
            {
                var known = depts.Any(d => d.ExecDeptId == exd && Normalize(d.Name) == Normalize(dn)) || newDepts.Any(d => d.Item1 == exd && Normalize(d.Item2) == Normalize(dn));
                if (!known)
                {
                    if (source == "qpr") newDepts.Add((exd, dn));
                    else { p.Warnings.Add($"الإدارة «{dn}» غير موجودة في الهيكل؛ يبقى الموظف بلا إدارة حتى تُضاف."); dn = ""; }
                }
            }
            p.DeptName = dn == "" ? null : dn;

            p.JobTitle = Clean(row.JobTitle);
            if (p.JobTitle == "" && cur is null && source == "hr_file" && !p.Placeholder) p.Errors.Add("المسمى الوظيفي فارغ.");
            p.Grade = Clean(row.Grade);
            if (p.Grade != "" && !grades.Contains(p.Grade) && !res.GradesToCreate.Contains(p.Grade)) res.GradesToCreate.Add(p.Grade);
            p.Email = (row.Email ?? "").Trim().ToLowerInvariant();
            if (p.Email != "" && !p.Email.Contains('@')) p.Errors.Add("البريد الإلكتروني غير صحيح.");
            p.HireDate = ParseDate(row.HireDate, out var badDate);
            if (badDate) p.Errors.Add($"تاريخ المباشرة «{row.HireDate}» غير مفهوم.");
            p.ManagerNo = Clean(row.ManagerNo);
        }

        // المدير المباشر: من الملف أو من القاعدة، بلا حلقات في المرجع الإداري
        var managerOf = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in existing)
            managerOf[e.EmployeeNo] = e.ManagerId is int mid ? existing.FirstOrDefault(x => x.Id == mid)?.EmployeeNo : null;
        foreach (var p in res.Rows.Where(r => r.EmployeeNo != ""))
        {
            if (p.ManagerNo == "") { if (source == "hr_file" || p.Id is null) managerOf[p.EmployeeNo] = null; continue; }
            if (string.Equals(p.ManagerNo, p.EmployeeNo, StringComparison.OrdinalIgnoreCase)) { p.Errors.Add("الموظف مدير نفسه."); continue; }
            if (!fileNos.Contains(p.ManagerNo!) && !byNo.ContainsKey(p.ManagerNo!)) { p.Errors.Add($"المدير المباشر برقم {p.ManagerNo} غير موجود في الملف ولا في النظام."); continue; }
            managerOf[p.EmployeeNo] = p.ManagerNo;
        }
        foreach (var p in res.Rows.Where(r => r.EmployeeNo != "" && r.ManagerNo != ""))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { p.EmployeeNo };
            var cursor = p.EmployeeNo;
            for (var i = 0; i < 60 && managerOf.TryGetValue(cursor, out var next) && next is not null; i++)
            {
                if (!seen.Add(next)) { p.Errors.Add("حلقة في المرجع الإداري: يعود التسلسل إلى الموظف نفسه."); break; }
                cursor = next;
            }
        }

        // الفروق مع القائم
        foreach (var p in res.Rows)
        {
            if (p.Errors.Count > 0) { p.Action = "error"; continue; }
            if (!byNo.TryGetValue(p.EmployeeNo, out var cur)) { p.Action = "new"; continue; }
            void Diff(string field, string? before, string? after) { if ((before ?? "") != (after ?? "")) p.Changes.Add(new Change { Field = field, Before = before, After = after }); }
            var hr = source == "hr_file";
            if (hr || cur.FullName == "") if (p.FullName != "") Diff("الاسم", cur.FullName, p.FullName);
            if (hr || cur.JobTitle == "") if (p.JobTitle != "") Diff("المسمى", cur.JobTitle, p.JobTitle);
            if (hr || cur.GradeCode is null) if (p.Grade != "") Diff("الدرجة", cur.GradeCode, p.Grade);
            if (hr || cur.Email == "") if (p.Email != "") Diff("البريد", cur.Email, p.Email);
            if (hr || cur.HireDate is null) if (p.HireDate is not null) Diff("تاريخ المباشرة", cur.HireDate?.ToString("yyyy-MM-dd"), p.HireDate?.ToString("yyyy-MM-dd"));
            if (hr) Diff("حالة الخدمة", cur.ServiceStatus, p.Status);
            if (p.ExecDeptId != cur.ExecDeptId && Clean(rows.First(r => r.RowNo == p.RowNo).ExecDept) != "")
                Diff("الإدارة التنفيذية", execDepts.FirstOrDefault(x => x.Id == cur.ExecDeptId)?.ShortName, execDepts.FirstOrDefault(x => x.Id == p.ExecDeptId)?.ShortName);
            var curDept = cur.DepartmentId is int cd ? deptName[cd] : null;
            if (p.DeptName is not null && (source == "qpr" || cur.DepartmentId is null)) Diff("الإدارة", curDept, p.DeptName);
            var curMgr = cur.ManagerId is int cm ? existing.FirstOrDefault(x => x.Id == cm)?.EmployeeNo : null;
            if (hr || cur.ManagerId is null) if (p.ManagerNo != "" || hr) Diff("المدير المباشر", curMgr, p.ManagerNo == "" ? null : p.ManagerNo);
            p.Action = p.Changes.Count > 0 ? "update" : "same";
        }

        res.DepartmentsToCreate = newDepts.Select(d => $"{execDepts.First(x => x.Id == d.Item1).ShortName} / {d.Item2}").ToList();
        if (source == "hr_file")
        {
            var covered = res.Rows.Where(r => r.ExecDeptId is not null).Select(r => r.ExecDeptId).ToHashSet();
            res.Missing = existing.Where(e => e.IsActive && !e.IsPlaceholder && !fileNos.Contains(e.EmployeeNo) && covered.Contains(e.ExecDeptId))
                .Select(e => (object)new { e.EmployeeNo, e.FullName, e.JobTitle }).ToList();
        }
        return res;
    }

    public static async Task Apply(SqlConnection db, SqlTransaction tx, Session me, Result plan, ImportReq req)
    {
        var execDepts = (await db.QueryAsync<ExecDeptRow>("SELECT Id, SectorId, Name, ShortName, SortOrder FROM dbo.ExecDepts", transaction: tx)).ToList();
        foreach (var label in plan.DepartmentsToCreate)
        {
            var parts = label.Split(" / ", 2);
            var ex = execDepts.First(x => x.ShortName == parts[0]).Id;
            await db.ExecuteAsync("INSERT INTO dbo.Departments (ExecDeptId, Name, SortOrder) SELECT @ex, @name, COUNT(*) + 1 FROM dbo.Departments WHERE ExecDeptId = @ex", new { ex, name = parts[1] }, tx);
        }
        foreach (var g in plan.GradesToCreate)
        {
            var digits = new string(g.Where(char.IsDigit).ToArray());
            var rank = int.TryParse(digits, out var n) ? n : 99;
            await db.ExecuteAsync("INSERT INTO dbo.Grades (Code, [Rank], Name) VALUES (@g, @rank, @g)", new { g, rank }, tx);
        }
        var depts = (await db.QueryAsync<DepartmentRow>("SELECT Id, ExecDeptId, Name, IsActive, SortOrder FROM dbo.Departments", transaction: tx)).ToList();
        int? DeptId(int? ex, string? name) => ex is null || name is null ? null : depts.FirstOrDefault(d => d.ExecDeptId == ex && Normalize(d.Name) == Normalize(name))?.Id;

        var now = AppClock.UtcNow;
        foreach (var p in plan.Rows.Where(r => r.Action == "new"))
            p.Id = await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.Employees (EmployeeNo, FullName, Email, JobTitle, GradeCode, SectorId, ExecDeptId, DepartmentId, HireDate, ServiceStatus, IsPlaceholder, IsActive)
 OUTPUT INSERTED.Id VALUES (@no, @name, @email, @title, @grade, @sector, @ex, @dept, @hire, @status, @ph, @active)",
                new
                {
                    no = p.EmployeeNo, name = p.FullName, email = p.Email ?? "", title = p.JobTitle ?? "", grade = p.Grade == "" ? null : p.Grade, sector = p.SectorId,
                    ex = p.ExecDeptId, dept = DeptId(p.ExecDeptId, p.DeptName), hire = p.HireDate, status = p.Status, ph = p.Placeholder, active = p.Status != "ended",
                }, tx);
        foreach (var p in plan.Rows.Where(r => r.Action == "update"))
            foreach (var c in p.Changes)
            {
                var (col, value) = c.Field switch
                {
                    "الاسم" => ("FullName", (object?)c.After),
                    "المسمى" => ("JobTitle", c.After),
                    "الدرجة" => ("GradeCode", c.After),
                    "البريد" => ("Email", c.After ?? ""),
                    "تاريخ المباشرة" => ("HireDate", c.After is null ? null : DateTime.Parse(c.After, CultureInfo.InvariantCulture)),
                    "حالة الخدمة" => ("ServiceStatus", c.After),
                    "الإدارة التنفيذية" => ("ExecDeptId", p.ExecDeptId),
                    "الإدارة" => ("DepartmentId", DeptId(p.ExecDeptId, p.DeptName)),
                    _ => ("", null),
                };
                if (col == "") continue;
                await db.ExecuteAsync($"UPDATE dbo.Employees SET [{col}] = @value, UpdatedAt = @now WHERE Id = @id", new { value, now, id = p.Id }, tx);
                if (col == "ServiceStatus") await db.ExecuteAsync("UPDATE dbo.Employees SET IsActive = CASE WHEN ServiceStatus = 'ended' THEN 0 ELSE 1 END WHERE Id = @id", new { id = p.Id }, tx);
            }
        // المرجع الإداري بعد إنشاء الجميع
        var ids = (await db.QueryAsync<(int Id, string EmployeeNo)>("SELECT Id, EmployeeNo FROM dbo.Employees", transaction: tx)).ToDictionary(x => x.EmployeeNo, x => x.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var p in plan.Rows.Where(r => r.Action == "new" || r.Changes.Any(c => c.Field == "المدير المباشر")))
        {
            var mgr = p.ManagerNo is { Length: > 0 } m ? ids[m] : (int?)null;
            await db.ExecuteAsync("UPDATE dbo.Employees SET ManagerId = @mgr WHERE Id = @id", new { mgr, id = p.Id }, tx);
        }
        if (req.DeactivateMissing == true && plan.Source == "hr_file")
            foreach (dynamic m in plan.Missing)
                await db.ExecuteAsync("UPDATE dbo.Employees SET IsActive = 0, ServiceStatus = 'ended', UpdatedAt = @now WHERE EmployeeNo = @no", new { now, no = (string)m.EmployeeNo }, tx);

        var summary = $"جديد {plan.Rows.Count(r => r.Action == "new")}، تحديث {plan.Rows.Count(r => r.Action == "update")}، إدارات جديدة {plan.DepartmentsToCreate.Count}";
        await db.ExecuteAsync("INSERT INTO dbo.ImportBatches (Source, FileName, Summary, AppliedBy) VALUES (@s, @f, @summary, @u)",
            new { s = plan.Source, f = Clean(req.FileName), summary, u = me.UserId }, tx);
        await Audit(db, tx, me, plan.Source == "qpr" ? "استيراد من المنصة الربعية" : "استيراد ملف الموظفين", "import", Clean(req.FileName), summary,
            after: plan.Rows.Where(r => r.Action is "new" or "update").Select(r => new { r.EmployeeNo, r.Action, r.Changes }));
    }
}
