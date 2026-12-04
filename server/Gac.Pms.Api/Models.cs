namespace Gac.Pms.Api;

// ---------------------------------------------------------------- الطلبات
public record LoginReq(string? Email, string? Password);
public record PasswordReq(string? Current, string? Next);
public record DepartmentReq(int ExecDeptId, string? Name, bool? IsActive);
public record GradeReq(string Code, int Rank, string? Name, bool? IsActive);
public record HolidayReq(DateTime Date, string? Name);
public record UserReq(string? Email, string? DisplayName, int? EmployeeId, List<string>? Roles, string? Password, bool? IsActive, bool? MustChangePassword);
public record BulkAccountsReq(string? Password, List<int>? EmployeeIds);
public record DelegationReq(int FromEmployeeId, int ToEmployeeId, DateTime StartDate, DateTime EndDate, string? Reason, decimal? MaxGoalWeight = null);
public record ReasonReq(string? Reason);
public record TextReq(string? Text);

public record ImportRow(int RowNo, string? EmployeeNo, string? FullName, string? Email, string? JobTitle, string? Grade,
    string? ExecDept, string? Department, string? ManagerNo, string? HireDate, string? Status);
public record ImportReq(string? Source, string? FileName, List<ImportRow>? Rows, List<ImportDept>? Departments, bool? DeactivateMissing);
public record ImportDept(string? ExecDept, string? Name);

public record CycleReq(int Year, int? CopyFrom);
public record SettingsReq(int MinGoals, int MaxGoals, decimal MinGoalWeight, int MinQualGoals, int MinGoalMonths, int ConsentDays,
    int ConsentReminderDay, int ActionReminderDays, int NewHirePlanDays, DateTime DirectChangeUntil, int GoalTextMax, int DevGoalMax, int DevMethodsMax,
    DateTime StartDate, DateTime EndDate, string? Reason);
public record PhaseReq(string Code, DateTime OpensOn, DateTime ClosesOn);
public record PhasesReq(List<PhaseReq> Phases, string? Reason);
public record ElementReq(string Code, string? Name, decimal Weight, decimal MaxScore, string? Source);
public record LevelReq(string Code, string? Name, bool HasGoals, bool HasStandards, bool IsLeader, List<ElementReq> Elements);
public record LevelsReq(List<LevelReq> Levels, string? Reason);
public record ProfileCompReq(int CompetencyId, int Mastery);
public record ProfileReq(int? Id, string? Pattern, string? Label, string LevelCode, bool IsActive, string? Note, List<ProfileCompReq> Competencies);
public record ProfilesReq(List<ProfileReq> Profiles, string? Reason);
public record QualLevelReq(int Level, string? Text);
public record QualGoalReq(int? Id, string? Axis, string? Title, string? Description, bool IsActive, bool IsInterim, List<QualLevelReq>? Levels);
public record QualGoalsReq(List<QualGoalReq> Goals);
public record KpiReq(int? Id, int ExecDeptId, int? DepartmentId, string? Code, string? Name, string? Kind, string? Unit, decimal? Target, string? Direction, string? Source, bool IsActive);
public record KpisReq(List<KpiReq> Kpis, bool? ReplaceAll);
public record BankGoalReq(int? Id, int? ExecDeptId, int? DepartmentId, string? JobTitle, string? Text, string? Indicator, string? TargetType, string? Direction, string? Formula, string? DataSource, bool IsActive);
public record BankReq(List<BankGoalReq> Goals);
public record RosterReq(string? LevelCode, int? TitleProfileId, bool? IsIncluded, bool? ForcedExcluded, int? ManagerId, string? Reason);
public record ExtendReq(List<int>? CycleEmployeeIds, int? ExecDeptId, DateTime DueDate, string? Reason);

public record OutcomeReq(string? Outcome, int Level);
public record GoalReq(string Kind, string? Text, int? KpiId, int? QualGoalId, string? TargetType, decimal? TargetValue, string? Direction,
    string? Formula, string? DataSource, DateTime? StartDate, DateTime? EndDate, decimal Weight, string? Details, List<OutcomeReq>? Outcomes);
public record DevItemReq(int? CompetencyId, int? ElementId, int? CurrentMastery, int? TargetMastery, string? Priority, string? DevGoal,
    List<string>? Methods, string? Activity, string? Measure, int? TargetQuarter, string? Resources);
public record PlanReq(List<GoalReq>? Goals, List<DevItemReq>? DevPlan, bool Submit);
public record AttachmentReq(string? FileName, string? ContentType, string? Base64);
public record ChangeReq(List<GoalReq>? Goals, string? Reason, List<AttachmentReq>? Attachments);
public record DecisionReq(string? Decision, string? Note);
public record CheckInReq(DateTime? MeetingDate, string? Progress, string? Note);

// ---------------------------------------------------------------- الصفوف
public class ExecDeptRow { public int Id { get; set; } public int SectorId { get; set; } public string Name { get; set; } = ""; public string ShortName { get; set; } = ""; public int SortOrder { get; set; } }
public class DepartmentRow { public int Id { get; set; } public int ExecDeptId { get; set; } public string Name { get; set; } = ""; public bool IsActive { get; set; } public int SortOrder { get; set; } }
public class EmployeeRow
{
    public int Id { get; set; }
    public string EmployeeNo { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string? GradeCode { get; set; }
    public int? SectorId { get; set; }
    public int? ExecDeptId { get; set; }
    public int? DepartmentId { get; set; }
    public int? ManagerId { get; set; }
    public DateTime? HireDate { get; set; }
    public string ServiceStatus { get; set; } = "active";
    public bool IsPlaceholder { get; set; }
    public bool IsActive { get; set; }
    public bool HasAccount { get; set; }
}
public class CycleRow
{
    public int Id { get; set; }
    public int Year { get; set; }
    public string Name { get; set; } = "";
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public string Status { get; set; } = "";
    public bool IsArchive { get; set; }
    public DateTime? LaunchedAt { get; set; }
}
public class SettingsRow
{
    public int CycleId { get; set; }
    public int MinGoals { get; set; }
    public int MaxGoals { get; set; }
    public decimal MinGoalWeight { get; set; }
    public decimal MaxGoalWeight { get; set; } = 55;
    public int MinQualGoals { get; set; }
    public int MinGoalMonths { get; set; }
    public int ConsentDays { get; set; }
    public int ConsentReminderDay { get; set; }
    public int ActionReminderDays { get; set; }
    public int NewHirePlanDays { get; set; }
    public DateTime DirectChangeUntil { get; set; }
    public int GoalTextMax { get; set; }
    public int DevGoalMax { get; set; }
    public int DevMethodsMax { get; set; }
}
public class LevelRow { public string Code { get; set; } = ""; public string Name { get; set; } = ""; public bool HasGoals { get; set; } public bool HasStandards { get; set; } public bool IsLeader { get; set; } public int SortOrder { get; set; } }
public class ElementRow { public string LevelCode { get; set; } = ""; public string Code { get; set; } = ""; public string Name { get; set; } = ""; public decimal Weight { get; set; } public decimal MaxScore { get; set; } public string Source { get; set; } = ""; public int SortOrder { get; set; } }
public class ProfileRow { public int Id { get; set; } public string Pattern { get; set; } = ""; public string Label { get; set; } = ""; public string LevelCode { get; set; } = ""; public bool IsActive { get; set; } public string Note { get; set; } = ""; }

public class RecordRow
{
    public int Id { get; set; }
    public int CycleId { get; set; }
    public int EmployeeId { get; set; }
    public string? LevelCode { get; set; }
    public int? TitleProfileId { get; set; }
    public int? ManagerId { get; set; }
    public bool IsIncluded { get; set; }
    public bool ForcedExcluded { get; set; }
    public string RewardEligible { get; set; } = "yes";
    public string? SpecialCase { get; set; }
    public bool InternalOnly { get; set; }
    public int? MaxGoals { get; set; }
    public bool NoMinGoals { get; set; }
    public DateTime? PlanDueDate { get; set; }
    public string OverrideReason { get; set; } = "";
    public string State { get; set; } = "";
    public DateTime StateAt { get; set; }
    public DateTime? ManagerApprovedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public bool AutoApproved { get; set; }
    public int PlanVersion { get; set; }
    public DateTime? ChangeExceptionUntil { get; set; }
    public int? SickLeaveDays { get; set; }
    public int? WorkedDays { get; set; }
    public bool Frozen { get; set; }
}

public class GoalRow
{
    public int Id { get; set; }
    public string Kind { get; set; } = "";
    public int SortOrder { get; set; }
    public string Text { get; set; } = "";
    public int? KpiId { get; set; }
    public int? QualGoalId { get; set; }
    public string? TargetType { get; set; }
    public decimal? TargetValue { get; set; }
    public string? Direction { get; set; }
    public string Formula { get; set; } = "";
    public string DataSource { get; set; } = "";
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public decimal Weight { get; set; }
    public string Details { get; set; } = "";
    public List<OutcomeRow> Outcomes { get; set; } = [];
}
public class OutcomeRow { public int GoalId { get; set; } public int SortOrder { get; set; } public string Outcome { get; set; } = ""; public int Level { get; set; } }
public class DevItemRow
{
    public int Id { get; set; }
    public int SortOrder { get; set; }
    public int? CompetencyId { get; set; }
    public int? ElementId { get; set; }
    public int? CurrentMastery { get; set; }
    public int? TargetMastery { get; set; }
    public string? Priority { get; set; }
    public string DevGoal { get; set; } = "";
    public string Methods { get; set; } = "";
    public string Activity { get; set; } = "";
    public string Measure { get; set; } = "";
    public int? TargetQuarter { get; set; }
    public string Resources { get; set; } = "";
}

/// <summary>مخالفة قاعدة: رمز القاعدة في الوثيقة ونص يشرحها (NFR-12).</summary>
public record Issue(string Rule, string Message, bool Blocking = true);
