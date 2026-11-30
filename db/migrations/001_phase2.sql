-- المرحلة الثانية: تغيير الأهداف (PR-04) والمراجعات الدورية (PR-03).
-- يُطبَّق مرة واحدة على كل قاعدة (قائمة أو جديدة)، ويُسجَّل في dbo.SchemaMigrations.

-- نص الهدف بلا حد أقصى لطوله (قرار 30 نوفمبر 2026)
ALTER TABLE dbo.Goals DROP CONSTRAINT DF_Goals_Text;
ALTER TABLE dbo.Goals ALTER COLUMN [Text] NVARCHAR(MAX) NOT NULL;
ALTER TABLE dbo.Goals ADD CONSTRAINT DF_Goals_Text DEFAULT (N'') FOR [Text];
GO

-- استثناء الموارد البشرية لرفع طلب تغيير بعد فتح تقييم نهاية العام (BR-CHG-03)
ALTER TABLE dbo.CycleEmployees ADD ChangeExceptionUntil DATE NULL;
-- من طلب الإصدار، ومن أي طلب تغيير جاء (BR-CHG-04)
ALTER TABLE dbo.PlanVersions ADD RequestedBy INT NULL CONSTRAINT FK_PlanVersions_Requester REFERENCES dbo.Users(Id);
ALTER TABLE dbo.PlanVersions ADD ChangeRequestId INT NULL;
ALTER TABLE dbo.PlanVersions ADD Kind VARCHAR(20) NOT NULL CONSTRAINT DF_PlanVersions_Kind DEFAULT ('planning'); -- planning | direct | request
GO

CREATE TABLE dbo.GoalChangeRequests (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_GoalChangeRequests PRIMARY KEY,
  CycleEmployeeId INT            NOT NULL CONSTRAINT FK_GCR_Records REFERENCES dbo.CycleEmployees(Id),
  [State]         VARCHAR(20)    NOT NULL, -- awaiting_hr | returned | approved | rejected | withdrawn
  BaseVersion     INT            NOT NULL, -- الإصدار النافذ عند رفع الطلب
  Proposed        NVARCHAR(MAX)  NOT NULL, -- الأهداف المقترحة (JSON)
  Reason          NVARCHAR(MAX)  NOT NULL, -- الأسباب والمبررات
  RequestedBy     INT            NOT NULL CONSTRAINT FK_GCR_Requester REFERENCES dbo.Users(Id),
  OnBehalfOfEmployeeId INT       NULL CONSTRAINT FK_GCR_Behalf REFERENCES dbo.Employees(Id),
  SubmittedAt     DATETIME2(0)   NOT NULL,
  DecidedBy       INT            NULL CONSTRAINT FK_GCR_Decider REFERENCES dbo.Users(Id),
  DecidedAt       DATETIME2(0)   NULL,
  DecisionNote    NVARCHAR(2000) NOT NULL CONSTRAINT DF_GCR_Note DEFAULT (N''),
  IsException     BIT            NOT NULL CONSTRAINT DF_GCR_Exception DEFAULT (0),
  CreatedAt       DATETIME2(0)   NOT NULL CONSTRAINT DF_GCR_CreatedAt DEFAULT (SYSUTCDATETIME())
);
CREATE INDEX IX_GCR_Record ON dbo.GoalChangeRequests (CycleEmployeeId);
CREATE INDEX IX_GCR_State ON dbo.GoalChangeRequests ([State]);

CREATE TABLE dbo.ChangeAttachments (
  Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ChangeAttachments PRIMARY KEY,
  RequestId   INT            NOT NULL CONSTRAINT FK_ChangeAttachments_Requests REFERENCES dbo.GoalChangeRequests(Id),
  FileName    NVARCHAR(260)  NOT NULL,
  ContentType VARCHAR(100)   NOT NULL,
  SizeBytes   INT            NOT NULL,
  Content     VARBINARY(MAX) NOT NULL,
  UploadedBy  INT            NOT NULL CONSTRAINT FK_ChangeAttachments_Users REFERENCES dbo.Users(Id),
  UploadedAt  DATETIME2(0)   NOT NULL CONSTRAINT DF_ChangeAttachments_At DEFAULT (SYSUTCDATETIME())
);

-- ملاحظات المراجعات الدورية (US-09): ملاحظة واحدة لكل موظف في كل مراجعة، اختيارية ولا تُقفل شيئاً
CREATE TABLE dbo.CheckIns (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CheckIns PRIMARY KEY,
  CycleEmployeeId INT            NOT NULL CONSTRAINT FK_CheckIns_Records REFERENCES dbo.CycleEmployees(Id),
  PhaseCode       VARCHAR(20)    NOT NULL, -- checkin1 | checkin2
  MeetingDate     DATE           NULL,
  Progress        VARCHAR(20)    NOT NULL, -- on_track | at_risk | off_track
  Note            NVARCHAR(MAX)  NOT NULL,
  AuthorUserId    INT            NOT NULL CONSTRAINT FK_CheckIns_Users REFERENCES dbo.Users(Id),
  OnBehalfOfEmployeeId INT       NULL CONSTRAINT FK_CheckIns_Behalf REFERENCES dbo.Employees(Id),
  CreatedAt       DATETIME2(0)   NOT NULL,
  UpdatedAt       DATETIME2(0)   NOT NULL,
  CONSTRAINT UQ_CheckIns UNIQUE (CycleEmployeeId, PhaseCode)
);

-- مسار طلب التغيير بياناتٍ في محرك الاعتماد
INSERT INTO dbo.WfStates (Stage, Code, Name, Owner, SortOrder) VALUES
 ('change', 'awaiting_hr', N'بانتظار الموارد البشرية', 'specialist', 1),
 ('change', 'returned', N'مُعاد للمدير', 'manager', 2),
 ('change', 'approved', N'معتمد', NULL, 3),
 ('change', 'rejected', N'مرفوض', NULL, 4),
 ('change', 'withdrawn', N'مسحوب', NULL, 5);
INSERT INTO dbo.WfTransitions (Stage, Action, FromState, ToState, Actor, RequiresReason, Name) VALUES
 ('change', 'submit', 'new', 'awaiting_hr', 'manager', 1, N'رفع طلب تغيير'),
 ('change', 'resubmit', 'returned', 'awaiting_hr', 'manager', 1, N'إعادة رفع الطلب'),
 ('change', 'approve', 'awaiting_hr', 'approved', 'specialist', 0, N'اعتماد الطلب'),
 ('change', 'reject', 'awaiting_hr', 'rejected', 'specialist', 1, N'رفض الطلب'),
 ('change', 'return', 'awaiting_hr', 'returned', 'specialist', 1, N'إعادة الطلب للمدير'),
 ('change', 'withdraw', 'awaiting_hr', 'withdrawn', 'manager', 0, N'سحب الطلب'),
 ('change', 'withdraw', 'returned', 'withdrawn', 'manager', 0, N'سحب الطلب');

INSERT INTO dbo.NotificationTemplates (Code, Title, Body) VALUES
 ('NT-03', N'موعد المراجعة الدورية', N'بدأت {phase} لدورة {cycle}. المراجعة موصى بها: ناقش تقدم موظفيك وسجّل ملاحظتك في النظام حتى {due}.'),
 ('NT-04', N'اقتراب نهاية التعديل المباشر', N'آخر موعد لتعديل أهداف موظفيك مباشرة في دورة {cycle} هو {due}. بعده يكون التعديل بطلب تعتمده الموارد البشرية.'),
 ('NT-05N', N'طلب تغيير أهداف جديد', N'رفع {author} طلب تغيير على أهداف {employee}. السبب: {note}'),
 ('NT-05X', N'طلب تغيير بانتظار قرارك', N'طلب تغيير أهداف {employee} بانتظار قرار الموارد البشرية منذ {days} أيام عمل.'),
 ('NT-05D', N'قرار طلب تغيير الأهداف', N'{decision} طلب تغيير أهداف {employee}. {note}'),
 ('NT-CHG', N'تعديل على أهدافك', N'عدّل {author} أهدافك في دورة {cycle}. السبب: {note}'),
 ('NT-CHK', N'ملاحظة المراجعة الدورية', N'سجّل {author} ملاحظة {phase} على أدائك في دورة {cycle}.');
