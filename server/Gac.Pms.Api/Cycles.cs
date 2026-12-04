using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>
/// إعداد الدورة وإطلاقها (PR-01): إعدادات منسوخة من الدورة السابقة وتُقفل بعد الإطلاق إلا بقرار موثق (BR-CFG-04)،
/// والمستويات وأوزانها، وملفات المسميات، والبنوك، والمؤشرات، وقائمة المشمولين وتصحيحها، ثم الإطلاق وفتح التخطيط.
/// </summary>
public static class Cycles
{
    private const string CycleSelect = "SELECT Id, [Year], Name, StartDate, EndDate, [Status], IsArchive, LaunchedAt FROM dbo.Cycles";
    private static readonly string[] Config = ["specialist", "admin"];

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/cycles", async (HttpContext ctx) =>
        {
            await using var db = await Open();
            await Me(ctx, db);
            return await db.QueryAsync<CycleRow>(CycleSelect + " ORDER BY [Year] DESC");
        });

        api.MapGet("/cycles/{id:int}/config", async (HttpContext ctx, int id) =>
        {
            await using var db = await Open();
            await Me(ctx, db);
            var cycle = await Cycle(db, id);
            using var g = await db.QueryMultipleAsync(@"
SELECT CycleId, MinGoals, MaxGoals, MinGoalWeight, MaxGoalWeight, MinQualGoals, MinGoalMonths, ConsentDays, ConsentReminderDay, ActionReminderDays, NewHirePlanDays, DirectChangeUntil, GoalTextMax, DevGoalMax, DevMethodsMax FROM dbo.CycleSettings WHERE CycleId = @id;
SELECT Code, Name, OpensOn, ClosesOn, Mandatory, IsOpen, SortOrder FROM dbo.CyclePhases WHERE CycleId = @id ORDER BY SortOrder;
SELECT Code, Name, HasGoals, HasStandards, IsLeader, SortOrder FROM dbo.JobLevels WHERE CycleId = @id ORDER BY SortOrder;
SELECT LevelCode, Code, Name, Weight, MaxScore, Source, SortOrder FROM dbo.LevelElements WHERE CycleId = @id ORDER BY LevelCode, SortOrder;
SELECT Id, Pattern, Label, LevelCode, IsActive, Note FROM dbo.TitleProfiles WHERE CycleId = @id ORDER BY Id;
SELECT tc.TitleProfileId, tc.CompetencyId, tc.Mastery FROM dbo.TitleCompetencies tc JOIN dbo.TitleProfiles p ON p.Id = tc.TitleProfileId WHERE p.CycleId = @id;
SELECT Id, Axis, Title, Description, IsInterim, IsActive, SortOrder FROM dbo.QualGoals WHERE CycleId = @id ORDER BY SortOrder;
SELECT l.QualGoalId, l.[Level], l.[Text] FROM dbo.QualGoalLevels l JOIN dbo.QualGoals q ON q.Id = l.QualGoalId WHERE q.CycleId = @id;
SELECT Id, ExecDeptId, DepartmentId, Code, Name, Kind, Unit, Target, Direction, Source, IsActive FROM dbo.DeptKpis WHERE CycleId = @id ORDER BY ExecDeptId, Kind, Code, Id;
SELECT Id, ExecDeptId, DepartmentId, JobTitle, [Text], Indicator, TargetType, Direction, Formula, DataSource, IsActive FROM dbo.GoalBank WHERE CycleId = @id ORDER BY Id;
SELECT Id, Kind, Name, Definition, SortOrder, IsActive FROM dbo.Competencies ORDER BY Kind, SortOrder;
SELECT Id, CompetencyId, Name, SortOrder, IsActive FROM dbo.CompetencyElements ORDER BY CompetencyId, SortOrder;
SELECT ElementId, Mastery, [Text] FROM dbo.ElementIndicators;
SELECT s.Id, s.Name, s.SortOrder, s.IsActive FROM dbo.PerfStandards s ORDER BY s.SortOrder;
SELECT StandardId, [Level], [Text] FROM dbo.PerfStandardLevels;", new { id });
            return Results.Ok(new
            {
                cycle,
                settings = await g.ReadSingleAsync<SettingsRow>(),
                phases = await g.ReadAsync(),
                levels = await g.ReadAsync<LevelRow>(),
                elements = await g.ReadAsync<ElementRow>(),
                profiles = await g.ReadAsync<ProfileRow>(),
                profileCompetencies = await g.ReadAsync(),
                qualGoals = await g.ReadAsync(),
                qualGoalLevels = await g.ReadAsync(),
                kpis = await g.ReadAsync(),
                goalBank = await g.ReadAsync(),
                competencies = await g.ReadAsync(),
                elementsLibrary = await g.ReadAsync(),
                indicators = await g.ReadAsync(),
                standards = await g.ReadAsync(),
                standardLevels = await g.ReadAsync(),
            });
        });

        // دورة جديدة بنسخ إعدادات دورة سابقة (US-01)
        api.MapPost("/cycles", async (HttpContext ctx, CycleReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            if (r.Year is < 2020 or > 2100) throw Bad("السنة غير صحيحة.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Cycles WHERE [Year] = @y", new { y = r.Year }, tx) > 0) throw Bad("توجد دورة لهذه السنة.");
            var from = r.CopyFrom ?? await db.ExecuteScalarAsync<int?>("SELECT TOP 1 Id FROM dbo.Cycles WHERE IsArchive = 0 ORDER BY [Year] DESC", transaction: tx)
                ?? throw Bad("لا توجد دورة سابقة لنسخ إعداداتها.");
            var shift = r.Year - await db.ExecuteScalarAsync<int>("SELECT [Year] FROM dbo.Cycles WHERE Id = @from", new { from }, tx);
            var id = await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.Cycles ([Year], Name, StartDate, EndDate, CopiedFrom) OUTPUT INSERTED.Id
 SELECT @y, N'دورة الأداء ' + CAST(@y AS NVARCHAR(4)), DATEADD(YEAR, @shift, StartDate), DATEADD(YEAR, @shift, EndDate), Id FROM dbo.Cycles WHERE Id = @from",
                new { y = r.Year, shift, from }, tx);
            await db.ExecuteAsync(@"
INSERT INTO dbo.CycleSettings (CycleId, MinGoals, MaxGoals, MinGoalWeight, MaxGoalWeight, MinQualGoals, MinGoalMonths, ConsentDays, ConsentReminderDay, ActionReminderDays, NewHirePlanDays, DirectChangeUntil, GoalTextMax, DevGoalMax, DevMethodsMax)
 SELECT @id, MinGoals, MaxGoals, MinGoalWeight, MaxGoalWeight, MinQualGoals, MinGoalMonths, ConsentDays, ConsentReminderDay, ActionReminderDays, NewHirePlanDays, DATEADD(YEAR, @shift, DirectChangeUntil), GoalTextMax, DevGoalMax, DevMethodsMax FROM dbo.CycleSettings WHERE CycleId = @from;
INSERT INTO dbo.CyclePhases (CycleId, Code, Name, OpensOn, ClosesOn, Mandatory, SortOrder) SELECT @id, Code, Name, DATEADD(YEAR, @shift, OpensOn), DATEADD(YEAR, @shift, ClosesOn), Mandatory, SortOrder FROM dbo.CyclePhases WHERE CycleId = @from;
INSERT INTO dbo.JobLevels (CycleId, Code, Name, HasGoals, HasStandards, IsLeader, SortOrder) SELECT @id, Code, Name, HasGoals, HasStandards, IsLeader, SortOrder FROM dbo.JobLevels WHERE CycleId = @from;
INSERT INTO dbo.LevelElements (CycleId, LevelCode, Code, Name, Weight, MaxScore, Source, SortOrder) SELECT @id, LevelCode, Code, Name, Weight, MaxScore, Source, SortOrder FROM dbo.LevelElements WHERE CycleId = @from;
INSERT INTO dbo.QualGoals (CycleId, Axis, Title, Description, IsInterim, IsActive, SortOrder) SELECT @id, Axis, Title, Description, IsInterim, IsActive, SortOrder FROM dbo.QualGoals WHERE CycleId = @from;
INSERT INTO dbo.QualGoalLevels (QualGoalId, [Level], [Text]) SELECT n.Id, l.[Level], l.[Text] FROM dbo.QualGoalLevels l JOIN dbo.QualGoals o ON o.Id = l.QualGoalId JOIN dbo.QualGoals n ON n.CycleId = @id AND n.Title = o.Title WHERE o.CycleId = @from;
INSERT INTO dbo.GoalBank (CycleId, ExecDeptId, DepartmentId, JobTitle, [Text], Indicator, TargetType, Direction, Formula, DataSource, IsActive) SELECT @id, ExecDeptId, DepartmentId, JobTitle, [Text], Indicator, TargetType, Direction, Formula, DataSource, IsActive FROM dbo.GoalBank WHERE CycleId = @from AND IsActive = 1;
INSERT INTO dbo.TitleProfiles (CycleId, Pattern, Label, LevelCode, IsActive, Note) SELECT @id, Pattern, Label, LevelCode, IsActive, Note FROM dbo.TitleProfiles WHERE CycleId = @from;
INSERT INTO dbo.TitleCompetencies (TitleProfileId, CompetencyId, Mastery) SELECT n.Id, tc.CompetencyId, tc.Mastery FROM dbo.TitleCompetencies tc JOIN dbo.TitleProfiles o ON o.Id = tc.TitleProfileId JOIN dbo.TitleProfiles n ON n.CycleId = @id AND n.Pattern = o.Pattern WHERE o.CycleId = @from;",
                new { id, from, shift }, tx);
            await Audit(db, tx, me, "إنشاء دورة", "cycle", id, r.Year.ToString(), reason: "منسوخة من الدورة " + from);
            await tx.CommitAsync();
            return Results.Ok(new { id });
        });

        api.MapPut("/cycles/{id:int}/settings", async (HttpContext ctx, int id, SettingsReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var c = await Cycle(db, id, tx);
            var reason = RequireDecision(c, r.Reason);
            if (r.MinGoals < 1 || r.MaxGoals < r.MinGoals || r.MaxGoals > 12) throw Bad("حدود عدد الأهداف غير صحيحة.");
            if (r.MinGoalWeight <= 0 || r.MinGoalWeight * r.MinGoals > 100) throw Bad("الحد الأدنى لوزن الهدف غير صحيح.");
            var maxWeight = r.MaxGoalWeight ?? 55m;
            if (maxWeight < r.MinGoalWeight || maxWeight > 100 || maxWeight * r.MaxGoals < 100) throw Bad("الحد الأعلى لوزن الهدف يجب ألا يقل عن الحد الأدنى، وأن يسمح ببلوغ مجموع 100% بالحد الأعلى لعدد الأهداف.");
            if (r.ConsentDays < 1 || r.ConsentReminderDay < 1 || r.ConsentReminderDay > r.ConsentDays) throw Bad("مهلة الموافقة وتذكيرها غير صحيحين.");
            if (r.EndDate <= r.StartDate) throw Bad("تاريخ نهاية الدورة قبل بدايتها.");
            if (r.MinQualGoals < 0 || r.MinGoalMonths < 1 || r.ActionReminderDays < 1 || r.NewHirePlanDays < 1 || r.DevGoalMax < 20 || r.DevMethodsMax < 1)
                throw Bad("قيمة غير صحيحة في الإعدادات.");
            var before = await db.QuerySingleAsync<SettingsRow>("SELECT * FROM dbo.CycleSettings WHERE CycleId = @id", new { id }, tx);
            await db.ExecuteAsync(@"UPDATE dbo.CycleSettings SET MinGoals = @MinGoals, MaxGoals = @MaxGoals, MinGoalWeight = @MinGoalWeight, MaxGoalWeight = @maxWeight, MinQualGoals = @MinQualGoals, MinGoalMonths = @MinGoalMonths,
 ConsentDays = @ConsentDays, ConsentReminderDay = @ConsentReminderDay, ActionReminderDays = @ActionReminderDays, NewHirePlanDays = @NewHirePlanDays, DirectChangeUntil = @DirectChangeUntil,
 GoalTextMax = @GoalTextMax, DevGoalMax = @DevGoalMax, DevMethodsMax = @DevMethodsMax WHERE CycleId = @id;
UPDATE dbo.Cycles SET StartDate = @StartDate, EndDate = @EndDate WHERE Id = @id;",
                new { r.MinGoals, r.MaxGoals, r.MinGoalWeight, maxWeight, r.MinQualGoals, r.MinGoalMonths, r.ConsentDays, r.ConsentReminderDay, r.ActionReminderDays, r.NewHirePlanDays, r.DirectChangeUntil, r.GoalTextMax, r.DevGoalMax, r.DevMethodsMax, r.StartDate, r.EndDate, id }, tx);
            await Audit(db, tx, me, "تعديل إعدادات الدورة", "cycle", id, c.Name, before, r, reason);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        api.MapPut("/cycles/{id:int}/phases", async (HttpContext ctx, int id, PhasesReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var c = await Cycle(db, id, tx);
            var reason = RequireDecision(c, r.Reason); // BR-CFG-11
            var before = await db.QueryAsync("SELECT Code, OpensOn, ClosesOn FROM dbo.CyclePhases WHERE CycleId = @id", new { id }, tx);
            foreach (var p in r.Phases)
            {
                if (p.ClosesOn < p.OpensOn) throw Bad("تاريخ إغلاق المرحلة قبل فتحها.");
                if (await db.ExecuteAsync("UPDATE dbo.CyclePhases SET OpensOn = @o, ClosesOn = @c WHERE CycleId = @id AND Code = @code", new { o = p.OpensOn.Date, c = p.ClosesOn.Date, id, code = p.Code }, tx) == 0)
                    throw Bad("مرحلة غير معروفة: " + p.Code);
            }
            await Audit(db, tx, me, "تعديل مواعيد المراحل", "cycle", id, c.Name, before, r.Phases, reason);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // المستويات وعناصرها وأوزانها: مجموع كل مستوى 100% بالضبط (BR-CFG-01/02، AC-12)
        api.MapPut("/cycles/{id:int}/levels", async (HttpContext ctx, int id, LevelsReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var c = await Cycle(db, id, tx);
            var reason = RequireDecision(c, r.Reason);
            foreach (var l in r.Levels)
            {
                var sum = l.Elements.Sum(e => e.Weight);
                if (sum != 100m) throw Bad($"BR-CFG-01: مجموع أوزان عناصر «{Clean(l.Name)}» يجب أن يكون 100%، والحالي {sum:0.##}%.");
                if (l.Elements.Any(e => e.Weight <= 0 || e.MaxScore <= 0)) throw Bad("كل عنصر له وزن وأقصى درجة أكبر من صفر.");
                if (l.Elements.Select(e => e.Code).Distinct().Count() != l.Elements.Count) throw Bad("رمز عنصر مكرر في المستوى.");
                if (l.HasGoals == l.Elements.All(e => e.Code != "goals")) throw Bad($"المستوى «{Clean(l.Name)}»: عنصر الأهداف يتبع خيار «له أهداف».");
                if (l.HasStandards == l.Elements.All(e => e.Code != "standards")) throw Bad($"المستوى «{Clean(l.Name)}»: عنصر معايير الأداء يتبع خيار «معايير الأداء».");
            }
            var before = await db.QueryAsync("SELECT LevelCode, Code, Weight FROM dbo.LevelElements WHERE CycleId = @id", new { id }, tx);
            foreach (var l in r.Levels)
            {
                if (await db.ExecuteAsync("UPDATE dbo.JobLevels SET Name = @name, HasGoals = @g, HasStandards = @s, IsLeader = @ld WHERE CycleId = @id AND Code = @code",
                        new { name = Clean(l.Name), g = l.HasGoals, s = l.HasStandards, ld = l.IsLeader, id, code = l.Code }, tx) == 0)
                    throw Bad("مستوى غير معروف: " + l.Code);
                await db.ExecuteAsync("DELETE FROM dbo.LevelElements WHERE CycleId = @id AND LevelCode = @code", new { id, code = l.Code }, tx);
                var i = 0;
                foreach (var e in l.Elements)
                    await db.ExecuteAsync("INSERT INTO dbo.LevelElements (CycleId, LevelCode, Code, Name, Weight, MaxScore, Source, SortOrder) VALUES (@id, @lc, @code, @name, @w, @max, @src, @i)",
                        new { id, lc = l.Code, code = e.Code, name = Clean(e.Name), w = e.Weight, max = e.MaxScore, src = e.Source is "manual" or "import" ? e.Source : "form", i = ++i }, tx);
            }
            await Audit(db, tx, me, "تعديل أوزان العناصر", "cycle", id, c.Name, before, r.Levels, reason);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // ملفات المسميات ومصفوفة الجدارات (BR-CFG-07/08/09)
        api.MapPut("/cycles/{id:int}/profiles", async (HttpContext ctx, int id, ProfilesReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var c = await Cycle(db, id, tx);
            var levels = (await db.QueryAsync<string>("SELECT Code FROM dbo.JobLevels WHERE CycleId = @id", new { id }, tx)).ToHashSet();
            var comps = (await db.QueryAsync<int>("SELECT Id FROM dbo.Competencies", transaction: tx)).ToHashSet();
            if (r.Profiles.Select(p => Normalize(p.Pattern)).Distinct().Count() != r.Profiles.Count) throw Bad("بادئة مسمى مكررة.");
            foreach (var p in r.Profiles)
            {
                if (Clean(p.Pattern) == "") throw Bad("بادئة المسمى فارغة.");
                if (!levels.Contains(p.LevelCode)) throw Bad("مستوى غير معروف في ملف المسمى " + p.Pattern);
                if (p.Competencies.Any(x => !comps.Contains(x.CompetencyId) || x.Mastery is < 1 or > 4)) throw Bad("جدارة أو مستوى إتقان غير صحيح في " + p.Pattern);
            }
            var before = await db.QueryAsync("SELECT Pattern, LevelCode, IsActive FROM dbo.TitleProfiles WHERE CycleId = @id", new { id }, tx);
            var keep = new List<int>();
            foreach (var p in r.Profiles)
            {
                int pid;
                if (p.Id is int existing && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.TitleProfiles WHERE Id = @existing AND CycleId = @id", new { existing, id }, tx) == 1)
                {
                    pid = existing;
                    await db.ExecuteAsync("UPDATE dbo.TitleProfiles SET Pattern = @pat, Label = @label, LevelCode = @lc, IsActive = @a, Note = @note WHERE Id = @pid",
                        new { pat = Clean(p.Pattern), label = Clean(p.Label) == "" ? Clean(p.Pattern) : Clean(p.Label), lc = p.LevelCode, a = p.IsActive, note = Clean(p.Note), pid }, tx);
                    await db.ExecuteAsync("DELETE FROM dbo.TitleCompetencies WHERE TitleProfileId = @pid", new { pid }, tx);
                }
                else
                    pid = await db.ExecuteScalarAsync<int>("INSERT INTO dbo.TitleProfiles (CycleId, Pattern, Label, LevelCode, IsActive, Note) OUTPUT INSERTED.Id VALUES (@id, @pat, @label, @lc, @a, @note)",
                        new { id, pat = Clean(p.Pattern), label = Clean(p.Label) == "" ? Clean(p.Pattern) : Clean(p.Label), lc = p.LevelCode, a = p.IsActive, note = Clean(p.Note) }, tx);
                keep.Add(pid);
                foreach (var x in p.Competencies.DistinctBy(x => x.CompetencyId))
                    await db.ExecuteAsync("INSERT INTO dbo.TitleCompetencies (TitleProfileId, CompetencyId, Mastery) VALUES (@pid, @cid, @m)", new { pid, cid = x.CompetencyId, m = x.Mastery }, tx);
            }
            // الملف المحذوف من القائمة يُعطَّل ولا يُحذف إن كان مستعملاً
            await db.ExecuteAsync("UPDATE dbo.TitleProfiles SET IsActive = 0 WHERE CycleId = @id AND Id NOT IN @keep", new { id, keep = keep.Count == 0 ? [0] : keep }, tx);
            await Audit(db, tx, me, "تعديل مصفوفة الجدارات والمسميات", "cycle", id, c.Name, before, r.Profiles, Clean(r.Reason));
            await tx.CommitAsync();
            return Results.NoContent();
        });

        api.MapPut("/cycles/{id:int}/qual-goals", async (HttpContext ctx, int id, QualGoalsReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var c = await Cycle(db, id, tx);
            if (r.Goals.Select(g => Normalize(g.Title)).Distinct().Count() != r.Goals.Count) throw Bad("عنوان هدف نوعي مكرر.");
            var i = 0;
            foreach (var g in r.Goals)
            {
                var title = Clean(g.Title);
                if (title == "" || Clean(g.Axis) == "") throw Bad("كل هدف نوعي له محور وعنوان.");
                int gid;
                if (g.Id is int existing && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.QualGoals WHERE Id = @existing AND CycleId = @id", new { existing, id }, tx) == 1)
                {
                    gid = existing;
                    await db.ExecuteAsync("UPDATE dbo.QualGoals SET Axis = @axis, Title = @title, Description = @d, IsActive = @a, IsInterim = @interim, SortOrder = @i WHERE Id = @gid",
                        new { axis = Clean(g.Axis), title, d = (g.Description ?? "").Trim(), a = g.IsActive, interim = g.IsInterim, i = ++i, gid }, tx);
                }
                else
                    gid = await db.ExecuteScalarAsync<int>("INSERT INTO dbo.QualGoals (CycleId, Axis, Title, Description, IsInterim, IsActive, SortOrder) OUTPUT INSERTED.Id VALUES (@id, @axis, @title, @d, @interim, @a, @i)",
                        new { id, axis = Clean(g.Axis), title, d = (g.Description ?? "").Trim(), interim = g.IsInterim, a = g.IsActive, i = ++i }, tx);
                await db.ExecuteAsync("DELETE FROM dbo.QualGoalLevels WHERE QualGoalId = @gid", new { gid }, tx);
                foreach (var l in (g.Levels ?? []).Where(l => l.Level is >= 1 and <= 5 && Clean(l.Text) != ""))
                    await db.ExecuteAsync("INSERT INTO dbo.QualGoalLevels (QualGoalId, [Level], [Text]) VALUES (@gid, @l, @t)", new { gid, l = l.Level, t = Clean(l.Text) }, tx);
            }
            await Audit(db, tx, me, "تحديث بنك الأهداف النوعية", "cycle", id, c.Name, after: r.Goals);
            await tx.CommitAsync();
            return Results.NoContent();
        });

        api.MapPut("/cycles/{id:int}/kpis", async (HttpContext ctx, int id, KpisReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var c = await Cycle(db, id, tx);
            if (r.ReplaceAll == true)
                await db.ExecuteAsync("UPDATE dbo.DeptKpis SET IsActive = 0 WHERE CycleId = @id AND Id NOT IN (SELECT KpiId FROM dbo.Goals WHERE KpiId IS NOT NULL) ; DELETE FROM dbo.DeptKpis WHERE CycleId = @id AND IsActive = 0 AND Id NOT IN (SELECT KpiId FROM dbo.Goals WHERE KpiId IS NOT NULL)", new { id }, tx);
            foreach (var k in r.Kpis)
            {
                var name = Clean(k.Name);
                if (name == "") throw Bad("اسم المؤشر فارغ.");
                var args = new { id, ex = k.ExecDeptId, dept = k.DepartmentId, code = Clean(k.Code), name, kind = k.Kind == "strategic" ? "strategic" : "operational", unit = Clean(k.Unit), k.Target,
                    dir = k.Direction is "down" ? "down" : "up", src = k.Source is "qpr" or "manual" ? k.Source : "excel", a = k.IsActive, kid = k.Id ?? 0 };
                if (k.Id is int && await db.ExecuteAsync(@"UPDATE dbo.DeptKpis SET ExecDeptId = @ex, DepartmentId = @dept, Code = @code, Name = @name, Kind = @kind, Unit = @unit, Target = @Target, Direction = @dir,
 Source = @src, IsActive = @a WHERE Id = @kid AND CycleId = @id", args, tx) == 1) continue;
                await db.ExecuteAsync(@"INSERT INTO dbo.DeptKpis (CycleId, ExecDeptId, DepartmentId, Code, Name, Kind, Unit, Target, Direction, Source, IsActive)
 VALUES (@id, @ex, @dept, @code, @name, @kind, @unit, @Target, @dir, @src, @a)", args, tx);
            }
            await Audit(db, tx, me, "تحديث مؤشرات الإدارات", "cycle", id, c.Name, after: new { count = r.Kpis.Count, r.ReplaceAll });
            await tx.CommitAsync();
            return Results.NoContent();
        });

        api.MapPut("/cycles/{id:int}/bank", async (HttpContext ctx, int id, BankReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var c = await Cycle(db, id, tx);
            foreach (var b in r.Goals)
            {
                if (Clean(b.Text) == "") throw Bad("نص الهدف المقترح فارغ.");
                var args = new { id, ex = b.ExecDeptId, dept = b.DepartmentId, title = Clean(b.JobTitle), text = Clean(b.Text), ind = Clean(b.Indicator), tt = b.TargetType ?? "pct",
                    dir = b.Direction ?? "up", f = Clean(b.Formula), ds = Clean(b.DataSource), a = b.IsActive, bid = b.Id ?? 0 };
                if (b.Id is int && await db.ExecuteAsync(@"UPDATE dbo.GoalBank SET ExecDeptId = @ex, DepartmentId = @dept, JobTitle = @title, [Text] = @text, Indicator = @ind, TargetType = @tt, Direction = @dir,
 Formula = @f, DataSource = @ds, IsActive = @a WHERE Id = @bid AND CycleId = @id", args, tx) == 1) continue;
                await db.ExecuteAsync(@"INSERT INTO dbo.GoalBank (CycleId, ExecDeptId, DepartmentId, JobTitle, [Text], Indicator, TargetType, Direction, Formula, DataSource, IsActive)
 VALUES (@id, @ex, @dept, @title, @text, @ind, @tt, @dir, @f, @ds, @a)", args, tx);
            }
            await Audit(db, tx, me, "تحديث بنك الأهداف الفردية", "cycle", id, c.Name, after: new { count = r.Goals.Count });
            await tx.CommitAsync();
            return Results.NoContent();
        });

        // قائمة المشمولين وتصنيفهم (US-02)
        api.MapGet("/cycles/{id:int}/roster", async (HttpContext ctx, int id) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, "specialist", "admin", "hr_exec", "ceo");
            return Results.Ok(await db.QueryAsync(@"SELECT r.Id, r.EmployeeId, e.EmployeeNo, e.FullName, e.JobTitle, e.GradeCode, e.ExecDeptId, e.DepartmentId, e.HireDate, e.ServiceStatus,
 r.LevelCode, r.TitleProfileId, p.Pattern AS ProfilePattern, r.ManagerId, m.FullName AS ManagerName, r.IsIncluded, r.ForcedExcluded, r.RewardEligible, r.SpecialCase, r.InternalOnly,
 r.PlanDueDate, r.OverrideReason, r.[State], (SELECT COUNT(*) FROM dbo.RecordCompetencies rc WHERE rc.CycleEmployeeId = r.Id) AS Competencies
 FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId LEFT JOIN dbo.Employees m ON m.Id = r.ManagerId LEFT JOIN dbo.TitleProfiles p ON p.Id = r.TitleProfileId
 WHERE r.CycleId = @id ORDER BY e.ExecDeptId, e.FullName", new { id }));
        });

        // بناء القائمة من بيانات الموظفين: كاملة في المسودة، وإضافة الجدد فقط بعد الإطلاق (BR-LCH-01)
        api.MapPost("/cycles/{id:int}/sync", async (HttpContext ctx, int id) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var c = await Cycle(db, id, tx);
            var (added, updated, notes) = await Sync(db, tx, c);
            await Audit(db, tx, me, "بناء قائمة المشمولين", "cycle", id, c.Name, after: new { added, updated });
            await tx.CommitAsync();
            return Results.Ok(new { added, updated, notes });
        });

        // تصحيح تصنيف موظف بسبب إلزامي (US-02، BR-CFG-03)
        api.MapPut("/cycles/{id:int}/roster/{recordId:int}", async (HttpContext ctx, int id, int recordId, RosterReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            var reason = Clean(r.Reason);
            if (reason == "") throw Bad("اكتب سبب التصحيح.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable);
            var rec = await Planning.LoadRecord(db, recordId, tx);
            if (rec.CycleId != id) throw NotFound("السجل غير موجود في هذه الدورة.");
            var level = r.LevelCode ?? rec.LevelCode;
            if (level is not null && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.JobLevels WHERE CycleId = @id AND Code = @level", new { id, level }, tx) == 0) throw Bad("مستوى غير معروف.");
            var profile = r.TitleProfileId ?? rec.TitleProfileId;
            if (r.TitleProfileId is int tp)
            {
                var pl = await db.ExecuteScalarAsync<string?>("SELECT LevelCode FROM dbo.TitleProfiles WHERE Id = @tp AND CycleId = @id", new { tp, id }, tx) ?? throw Bad("ملف المسمى غير موجود.");
                if (r.LevelCode is null) level = pl;
            }
            var manager = r.ManagerId ?? rec.ManagerId;
            if (manager == rec.EmployeeId) throw Bad("لا يكون الموظف مديراً لنفسه.");
            if (rec.State is "awaiting_consent" or "approved" && (r.TitleProfileId is not null || r.LevelCode is not null))
                throw Bad("لا يتغير المستوى أو الجدارات بعد اعتماد المدير؛ أعد فتح السجل أولاً.");
            await db.ExecuteAsync(@"UPDATE dbo.CycleEmployees SET LevelCode = @level, TitleProfileId = @profile, ManagerId = @manager, IsIncluded = @inc, ForcedExcluded = @fx, OverrideReason = @reason WHERE Id = @recordId",
                new { level, profile, manager, inc = r.IsIncluded ?? rec.IsIncluded, fx = r.ForcedExcluded ?? rec.ForcedExcluded, reason, recordId }, tx);
            if (r.TitleProfileId is not null) await SnapshotCompetencies(db, tx, recordId, profile);
            if (rec.State == "not_required" && (r.IsIncluded ?? false))
                await db.ExecuteAsync("UPDATE dbo.CycleEmployees SET [State] = 'not_started' WHERE Id = @recordId", new { recordId }, tx);
            var after = await Planning.LoadRecord(db, recordId, tx);
            var name = await db.ExecuteScalarAsync<string>("SELECT FullName FROM dbo.Employees WHERE Id = @e", new { e = rec.EmployeeId }, tx) ?? "";
            await Audit(db, tx, me, "تصحيح تصنيف موظف", "record", recordId, name, rec, after, reason);
            await tx.CommitAsync();
            return Results.Ok(after);
        });

        // الإطلاق وفتح التخطيط (PR-01 الخطوة 10، BR-LCH-01)
        // الإطلاق وفتح المراحل بمسار اعتماد (قرار 4 ديسمبر 2026): المختص يرفع الطلب، والمدير التنفيذي للموارد البشرية يعتمده — انظر CycleApprovals
        api.MapPost("/cycles/{id:int}/launch", async (HttpContext ctx, int id) => await CycleApprovals.Request(ctx, id, "launch", null, await CycleApprovals.Reason(ctx)));

        // فتح مرحلة بطلب يُعتمد، وإغلاقها مباشرة
        api.MapPost("/cycles/{id:int}/phases/{code}/{op}", async (HttpContext ctx, int id, string code, string op) =>
        {
            if (op == "open") return await CycleApprovals.Request(ctx, id, "open", code, await CycleApprovals.Reason(ctx));
            if (op != "close") throw NotFound("الإجراء غير معروف.");
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var c = await Cycle(db, id, tx);
            if (c.Status != "open") throw Bad("الدورة غير مطلقة.");
            if (await db.ExecuteAsync("UPDATE dbo.CyclePhases SET IsOpen = 0 WHERE CycleId = @id AND Code = @code", new { id, code }, tx) == 0) throw NotFound("المرحلة غير موجودة.");
            await Audit(db, tx, me, "إغلاق مرحلة", "cycle", id, code);
            await tx.CommitAsync();
            return (IResult)Results.NoContent();
        });

        // تمديد مهلة التخطيط لموظفين أو لإدارة تنفيذية (BR-WF-03، BR-CFG-11)
        api.MapPost("/cycles/{id:int}/extend", async (HttpContext ctx, int id, ExtendReq r) =>
        {
            await using var db = await Open();
            var me = await Me(ctx, db, Config);
            var reason = Clean(r.Reason);
            if (reason == "") throw Bad("اكتب سبب التمديد.");
            await using var tx = (SqlTransaction)await db.BeginTransactionAsync();
            var c = await Cycle(db, id, tx);
            var n = r.ExecDeptId is int ex
                ? await db.ExecuteAsync("UPDATE r SET PlanDueDate = @d FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId WHERE r.CycleId = @id AND e.ExecDeptId = @ex AND r.[State] <> 'approved'", new { d = r.DueDate.Date, id, ex }, tx)
                : await db.ExecuteAsync("UPDATE dbo.CycleEmployees SET PlanDueDate = @d WHERE CycleId = @id AND Id IN @ids AND [State] <> 'approved'", new { d = r.DueDate.Date, id, ids = r.CycleEmployeeIds ?? [0] }, tx);
            await Audit(db, tx, me, "تمديد مهلة التخطيط", "cycle", id, c.Name, after: new { r.DueDate, r.ExecDeptId, r.CycleEmployeeIds, records = n }, reason: reason);
            await tx.CommitAsync();
            return Results.Ok(new { records = n });
        });
    }

    /// <summary>موانع الإطلاق: أوزان المستويات 100%، ولكل مشمول مستوى ومدير مباشر.</summary>
    public static async Task<List<string>> LaunchProblems(SqlConnection db, IDbTransaction tx, int id)
    {
        var c = await Cycle(db, id, tx);
        if (c.Status != "draft") return ["الدورة مطلقة سابقاً."];
        var problems = new List<string>();
        var sums = await db.QueryAsync<(string LevelCode, decimal Total)>("SELECT LevelCode, SUM(Weight) FROM dbo.LevelElements WHERE CycleId = @id GROUP BY LevelCode", new { id }, tx);
        problems.AddRange(sums.Where(x => x.Total != 100m).Select(x => $"مجموع أوزان المستوى {x.LevelCode} {x.Total:0.##}% وليس 100%."));
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.CycleEmployees WHERE CycleId = @id", new { id }, tx) == 0) await Sync(db, tx, c);
        var bad = (await db.QueryAsync<(string FullName, string? LevelCode, int? ManagerId)>(@"SELECT e.FullName, r.LevelCode, r.ManagerId FROM dbo.CycleEmployees r JOIN dbo.Employees e ON e.Id = r.EmployeeId
 WHERE r.CycleId = @id AND r.IsIncluded = 1 AND r.[State] <> 'not_required' AND (r.LevelCode IS NULL OR r.ManagerId IS NULL)", new { id }, tx)).ToList();
        problems.AddRange(bad.Select(b => b.LevelCode is null ? $"{b.FullName}: لم يُحدَّد المستوى الوظيفي." : $"{b.FullName}: لا يوجد مدير مباشر."));
        return problems;
    }

    public static ApiException LaunchBlocked(List<string> problems) =>
        new(422, "لا يمكن الإطلاق قبل معالجة ما يلي: " + string.Join(" ", problems.Take(20)) + (problems.Count > 20 ? $" و{problems.Count - 20} غيرها." : ""));

    /// <summary>تنفيذ الإطلاق بعد الاعتماد: فتح التخطيط وإبلاغ الموظفين.</summary>
    public static async Task Launch(SqlConnection db, IDbTransaction tx, Session me, int id)
    {
        var problems = await LaunchProblems(db, tx, id);
        if (problems.Count > 0) throw LaunchBlocked(problems);
        var c = await Cycle(db, id, tx);
        var now = AppClock.UtcNow;
        await db.ExecuteAsync("UPDATE dbo.Cycles SET [Status] = 'open', LaunchedAt = @now, LaunchedBy = @u WHERE Id = @id; UPDATE dbo.CyclePhases SET IsOpen = 1 WHERE CycleId = @id AND Code = 'planning';",
            new { id, now, u = me.UserId }, tx);
        var closes = await db.ExecuteScalarAsync<DateTime>("SELECT ClosesOn FROM dbo.CyclePhases WHERE CycleId = @id AND Code = 'planning'", new { id }, tx);
        var records = await db.QueryAsync<RecordRow>(Planning.RecordSelect + " WHERE CycleId = @id AND IsIncluded = 1 AND [State] = 'not_started'", new { id }, tx);
        foreach (var r in records)
            await Notify.Send(db, tx, "NT-01", r.EmployeeId, r.Id, new() { ["cycle"] = c.Name, ["due"] = (r.PlanDueDate ?? closes).ToString("yyyy-MM-dd") }, $"open-{r.Id}");
        await Audit(db, tx, me, "إطلاق الدورة وفتح التخطيط", "cycle", id, c.Name);
    }

    /// <summary>تنفيذ فتح المرحلة بعد الاعتماد، مع إعلان المراجعة نصف السنوية وتقييم نهاية العام.</summary>
    public static async Task OpenPhase(SqlConnection db, IDbTransaction tx, Session me, int id, string code)
    {
        var c = await Cycle(db, id, tx);
        if (c.Status != "open") throw Bad("الدورة غير مطلقة.");
        if (await db.ExecuteAsync("UPDATE dbo.CyclePhases SET IsOpen = 1 WHERE CycleId = @id AND Code = @code", new { id, code }, tx) == 0) throw NotFound("المرحلة غير موجودة.");
        await Audit(db, tx, me, "فتح مرحلة", "cycle", id, code);
        if (code == "midyear") await Midyear.Announce(db, tx, id); // US-13
        if (code == "yearend") await Yearend.Announce(db, tx, id);
    }

    private static async Task<CycleRow> Cycle(SqlConnection db, int id, IDbTransaction? tx = null) =>
        await db.QuerySingleOrDefaultAsync<CycleRow>(CycleSelect + " WHERE Id = @id", new { id }, tx) ?? throw NotFound("الدورة غير موجودة.");

    /// <summary>بعد الإطلاق لا يُعدَّل إلا بقرار موثق (BR-CFG-04، BR-CFG-11، P1-08).</summary>
    private static string RequireDecision(CycleRow c, string? reason)
    {
        var r = Clean(reason);
        if (c.Status != "draft" && r == "") throw Bad("BR-CFG-04: الإعدادات مقفلة بعد إطلاق الدورة، ولا تُعدَّل إلا بقرار موثق. اكتب رقم القرار وسببه.");
        return r;
    }

    private static async Task SnapshotCompetencies(SqlConnection db, IDbTransaction tx, int recordId, int? profileId)
    {
        await db.ExecuteAsync("DELETE FROM dbo.RecordCompetencies WHERE CycleEmployeeId = @recordId", new { recordId }, tx);
        if (profileId is int p)
            await db.ExecuteAsync("INSERT INTO dbo.RecordCompetencies (CycleEmployeeId, CompetencyId, Mastery) SELECT @recordId, CompetencyId, Mastery FROM dbo.TitleCompetencies WHERE TitleProfileId = @p",
                new { recordId, p }, tx);
    }

    public static async Task<(int Added, int Updated, List<object> Notes)> Sync(SqlConnection db, IDbTransaction tx, CycleRow c)
    {
        var id = c.Id;
        var profiles = (await db.QueryAsync<Classify.Profile>("SELECT Id, Pattern, LevelCode, IsActive FROM dbo.TitleProfiles WHERE CycleId = @id", new { id }, tx)).ToList();
        var newHireDays = await db.ExecuteScalarAsync<int>("SELECT NewHirePlanDays FROM dbo.CycleSettings WHERE CycleId = @id", new { id }, tx);
        var closes = DateOnly.FromDateTime(await db.ExecuteScalarAsync<DateTime>("SELECT ClosesOn FROM dbo.CyclePhases WHERE CycleId = @id AND Code = 'planning'", new { id }, tx));
        var holidays = await WorkDays.Holidays(db, tx);
        var employees = await db.QueryAsync<Classify.Input>(@"SELECT e.Id AS EmployeeId, e.JobTitle, g.[Rank] AS GradeRank, e.HireDate, e.ServiceStatus, e.IsPlaceholder, e.ManagerId
 FROM dbo.Employees e LEFT JOIN dbo.Grades g ON g.Code = e.GradeCode WHERE e.IsActive = 1 OR e.ServiceStatus = 'ended'", transaction: tx);
        var existing = (await db.QueryAsync<RecordRow>(Planning.RecordSelect + " WHERE CycleId = @id", new { id }, tx)).ToDictionary(r => r.EmployeeId);
        int added = 0, updated = 0;
        var notes = new List<object>();
        foreach (var e in employees)
        {
            var r = Classify.Run(e, c.Year, profiles, newHireDays, closes, holidays);
            if (r.Notes.Count > 0) notes.Add(new { e.EmployeeId, notes = r.Notes });
            var args = new
            {
                id, emp = e.EmployeeId, r.LevelCode, r.TitleProfileId, r.ManagerId, r.IsIncluded, r.ForcedExcluded, r.RewardEligible, r.SpecialCase, r.InternalOnly, r.MaxGoals, r.NoMinGoals,
                due = r.PlanDueDate?.ToDateTime(TimeOnly.MinValue), state = r.PlanNotRequired ? "not_required" : "not_started",
            };
            if (existing.TryGetValue(e.EmployeeId, out var cur))
            {
                // بعد الإطلاق لا يُعاد تصنيف من بدأ؛ والتصحيح اليدوي (بسبب) يُحفظ ولا يُستبدل.
                if (c.Status != "draft" || cur.OverrideReason != "") continue;
                await db.ExecuteAsync(@"UPDATE dbo.CycleEmployees SET LevelCode = @LevelCode, TitleProfileId = @TitleProfileId, ManagerId = @ManagerId, IsIncluded = @IsIncluded, ForcedExcluded = @ForcedExcluded,
 RewardEligible = @RewardEligible, SpecialCase = @SpecialCase, InternalOnly = @InternalOnly, MaxGoals = @MaxGoals, NoMinGoals = @NoMinGoals, PlanDueDate = @due, [State] = @state WHERE Id = @rid",
                    new { args.LevelCode, args.TitleProfileId, args.ManagerId, args.IsIncluded, args.ForcedExcluded, args.RewardEligible, args.SpecialCase, args.InternalOnly, args.MaxGoals, args.NoMinGoals, args.due, args.state, rid = cur.Id }, tx);
                await SnapshotCompetencies(db, tx, cur.Id, r.TitleProfileId);
                updated++;
                continue;
            }
            if (e.ServiceStatus == "ended" && !r.IsIncluded) continue;
            var rid = await db.ExecuteScalarAsync<int>(@"INSERT INTO dbo.CycleEmployees (CycleId, EmployeeId, LevelCode, TitleProfileId, ManagerId, IsIncluded, ForcedExcluded, RewardEligible, SpecialCase, InternalOnly, MaxGoals, NoMinGoals, PlanDueDate, [State], StateAt)
 OUTPUT INSERTED.Id VALUES (@id, @emp, @LevelCode, @TitleProfileId, @ManagerId, @IsIncluded, @ForcedExcluded, @RewardEligible, @SpecialCase, @InternalOnly, @MaxGoals, @NoMinGoals, @due, @state, SYSUTCDATETIME())", args, tx);
            await SnapshotCompetencies(db, tx, rid, r.TitleProfileId);
            added++;
            if (c.Status == "open" && r.IsIncluded && !r.PlanNotRequired)
                await Notify.Send(db, tx, "NT-01", e.EmployeeId, rid, new() { ["cycle"] = c.Name, ["due"] = (r.PlanDueDate ?? closes).ToString("yyyy-MM-dd") }, $"open-{rid}");
        }
        return (added, updated, notes);
    }
}
