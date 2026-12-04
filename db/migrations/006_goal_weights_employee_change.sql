-- تعديلات 4 ديسمبر 2026:
-- 1) حد أدنى 15% وحد أعلى 55% لوزن الهدف الواحد (BR-PLN-02).
-- 2) طلب تغيير الأهداف من الموظف نفسه: يرفعه لمديره المباشر، فيعتمده (فترة التعديل المباشر) أو يؤيده للموارد البشرية (بعدها).
ALTER TABLE dbo.CycleSettings ADD MaxGoalWeight DECIMAL(9,4) NOT NULL CONSTRAINT DF_CycleSettings_MaxGoalWeight DEFAULT 55;
GO
UPDATE dbo.CycleSettings SET MinGoalWeight = 15, MaxGoalWeight = 55;
ALTER TABLE dbo.GoalChangeRequests ADD ByEmployee BIT NOT NULL CONSTRAINT DF_GoalChangeRequests_ByEmployee DEFAULT 0,
  EndorsedBy INT NULL CONSTRAINT FK_GoalChangeRequests_Endorser REFERENCES dbo.Users(Id), EndorsedAt DATETIME2(0) NULL, EndorseNote NVARCHAR(MAX) NULL;
GO
INSERT INTO dbo.WfStates (Stage, Code, Name, Owner, SortOrder) VALUES
 ('change', 'awaiting_manager', N'بانتظار المدير المباشر', 'manager', 0),
 ('change', 'returned_emp', N'مُعاد للموظف', 'employee', 6);
INSERT INTO dbo.WfTransitions (Stage, Action, FromState, ToState, Actor, RequiresReason, Name) VALUES
 ('change', 'propose', 'new', 'awaiting_manager', 'employee', 1, N'رفع الموظف طلب تغيير أهدافه'),
 ('change', 'resubmit', 'returned_emp', 'awaiting_manager', 'employee', 1, N'إعادة رفع الطلب للمدير'),
 ('change', 'mgr_approve', 'awaiting_manager', 'approved', 'manager', 0, N'اعتماد المدير للطلب'),
 ('change', 'endorse', 'awaiting_manager', 'awaiting_hr', 'manager', 0, N'تأييد المدير ورفع الطلب للموارد البشرية'),
 ('change', 'mgr_reject', 'awaiting_manager', 'rejected', 'manager', 1, N'رفض المدير للطلب'),
 ('change', 'mgr_return', 'awaiting_manager', 'returned_emp', 'manager', 1, N'إعادة الطلب للموظف'),
 ('change', 'withdraw', 'awaiting_manager', 'withdrawn', 'employee', 0, N'سحب الطلب'),
 ('change', 'withdraw', 'returned_emp', 'withdrawn', 'employee', 0, N'سحب الطلب');
INSERT INTO dbo.NotificationTemplates (Code, Title, Body) VALUES
 ('NT-05E', N'طلب تغيير أهداف من موظفك', N'رفع {employee} طلب تغيير على أهدافه. السبب: {note}. راجعه واعتمده أو أعده أو ارفضه.'),
 ('NT-05R', N'قرار المدير على طلب تغيير أهدافك', N'{decision} مديرك المباشر طلب تغيير أهدافك. {note}');
