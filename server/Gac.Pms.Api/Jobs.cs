using Dapper;
using Microsoft.Data.SqlClient;
using static Gac.Pms.Api.Core;

namespace Gac.Pms.Api;

/// <summary>
/// المهام الدورية: الاعتماد بانقضاء مهلة موافقة الموظف (BR-PLN-14)، والتذكيرات (NT-01 قبل الإغلاق بـ 7 و3 أيام عمل،
/// وتذكير الموافقة في اليوم الثالث، وNT-02 بعد أيام عمل بلا إجراء)، وإرسال البريد المعلَّق.
/// تعمل كل 15 دقيقة، ويمكن لمدير النظام تشغيلها يدوياً.
/// </summary>
public sealed class Jobs(IConfiguration cfg, ILogger<Jobs> log, Mailer mailer) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!cfg.GetValue("Jobs:Enabled", true)) return;
        await Task.Delay(TimeSpan.FromSeconds(20), ct);
        while (!ct.IsCancellationRequested)
        {
            try { await RunOnce(mailer, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Periodic jobs failed."); }
            await Task.Delay(TimeSpan.FromMinutes(15), ct);
        }
    }

    public sealed record Summary(int AutoApproved, int Reminders, int Emailed);

    public static async Task<Summary> RunOnce(Mailer? mailer, CancellationToken ct = default)
    {
        await using var db = await Open();
        var today = AppClock.Today;
        var holidays = await WorkDays.Holidays(db);
        int auto = 0, reminders = 0;

        var cycles = await db.QueryAsync<(int Id, int ConsentDays, int ConsentReminderDay, int ActionReminderDays, DateTime ClosesOn)>(@"SELECT c.Id, s.ConsentDays, s.ConsentReminderDay, s.ActionReminderDays, p.ClosesOn
 FROM dbo.Cycles c JOIN dbo.CycleSettings s ON s.CycleId = c.Id JOIN dbo.CyclePhases p ON p.CycleId = c.Id AND p.Code = 'planning'
 WHERE c.[Status] = 'open' AND p.IsOpen = 1");
        foreach (var c in cycles)
        {
            var records = (await db.QueryAsync<RecordRow>(Planning.RecordSelect + " WHERE CycleId = @id AND IsIncluded = 1 AND [State] NOT IN ('approved', 'not_required')", new { id = c.Id })).ToList();
            foreach (var r in records)
            {
                var stateDay = DateOnly.FromDateTime(r.StateAt.AddHours(3));
                if (r.State == "awaiting_consent" && r.ManagerApprovedAt is DateTime ma)
                {
                    var approvedDay = DateOnly.FromDateTime(ma.AddHours(3));
                    var elapsed = WorkDays.Between(approvedDay, today, holidays);
                    if (elapsed > c.ConsentDays)
                    {
                        await using var tx = (SqlTransaction)await db.BeginTransactionAsync(ct);
                        var fresh = await Planning.LoadRecord(db, r.Id, tx);
                        if (fresh.State == "awaiting_consent")
                        {
                            await Planning.Transition(db, tx, null, fresh, "auto_approve", null, $"لم يوافق الموظف خلال {c.ConsentDays} أيام عمل من اعتماد المدير.");
                            await Audit(db, tx, null, "اعتماد الأهداف بانقضاء مهلة الموافقة", "plan", r.Id, reason: "BR-PLN-14");
                            await Notify.Planning(db, tx, "NT-02A", fresh, r.EmployeeId);
                            auto++;
                        }
                        await tx.CommitAsync(ct);
                        continue;
                    }
                    if (elapsed >= c.ConsentReminderDay)
                    {
                        await Notify.Planning(db, null, "NT-02E", r, r.EmployeeId, dedup: $"consent-{r.Id}-{r.PlanVersion}-{ma:yyyyMMddHHmm}");
                        reminders++;
                    }
                }
                else if (r.State == "awaiting_manager" && WorkDays.Between(stateDay, today, holidays) >= c.ActionReminderDays)
                {
                    await Notify.Planning(db, null, "NT-02X", r, r.ManagerId, dedup: $"mgr-{r.Id}-{r.StateAt:yyyyMMddHHmm}");
                    reminders++;
                }

                // NT-01: قبل إغلاق مرحلة التخطيط (أو مهلة السجل الخاصة) بـ 7 و3 أيام عمل
                var due = r.PlanDueDate is DateTime pd ? DateOnly.FromDateTime(pd) : DateOnly.FromDateTime(c.ClosesOn);
                if (today <= due)
                {
                    var left = WorkDays.Between(today, due, holidays);
                    foreach (var mark in new[] { 7, 3 })
                        if (left <= mark)
                        {
                            var stateName = await db.ExecuteScalarAsync<string>("SELECT Name FROM dbo.WfStates WHERE Stage = 'planning' AND Code = @s", new { s = r.State }) ?? r.State;
                            var to = r.State == "awaiting_manager" ? r.ManagerId : r.EmployeeId;
                            await Notify.Planning(db, null, "NT-01R", r, to, new() { ["due"] = due.ToString("yyyy-MM-dd"), ["state"] = stateName }, $"close-{r.Id}-{due:yyyyMMdd}-{mark}");
                            reminders++;
                            break;
                        }
                }
            }
        }

        // المرحلة الثانية: المراجعات الدورية، ونهاية التعديل المباشر، وطلبات التغيير بلا قرار
        reminders += await Changes.Reminders(db);
        // المرحلة الثالثة: تذكير المدراء قبل نهاية المراجعة نصف السنوية، وتذكير جلسات متابعة الأداء الشهري
        reminders += await Midyear.Reminders(db);
        reminders += await LowPerf.Reminders(db);
        reminders += await Yearend.Reminders(db);
        // المرحلة الخامسة: النشر للموظفين في تاريخه، وتنبيه اجتماع النتيجة (BR-REL-02)
        reminders += await Release.RunJobs(db);
        reminders += await Grievance.Reminders(db);

        // البريد المعلَّق: لكل إشعار لم يُرسل بعد إلى موظف له بريد
        var emailed = 0;
        if (mailer?.Configured == true)
        {
            var pending = await db.QueryAsync<(long Id, string Email, string Title, string Body)>(@"SELECT TOP 200 n.Id, e.Email, n.Title, n.Body FROM dbo.Notifications n
 JOIN dbo.Employees e ON e.Id = n.EmployeeId JOIN dbo.NotificationTemplates t ON t.Code = n.Code
 WHERE n.EmailedAt IS NULL AND t.IsEmail = 1 AND e.Email <> N'' ORDER BY n.Id");
            foreach (var p in pending)
            {
                try { await mailer.SendAsync(p.Email, p.Title, p.Body, ct); }
                catch (Exception) { continue; }
                await db.ExecuteAsync("UPDATE dbo.Notifications SET EmailedAt = SYSUTCDATETIME() WHERE Id = @id", new { id = p.Id });
                emailed++;
            }
        }
        return new Summary(auto, reminders, emailed);
    }
}
