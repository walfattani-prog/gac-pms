-- المرحلة الثالثة: المراجعة نصف السنوية (PR-05) ومتابعة الأداء المنخفض (PR-10).

-- المراجعة نصف السنوية: سجل واحد لكل موظف في الدورة يوثّقه المدير المباشر ويطّلع عليه الموظف
CREATE TABLE dbo.MidyearReviews (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_MidyearReviews PRIMARY KEY,
  CycleEmployeeId INT            NOT NULL CONSTRAINT FK_Midyear_Records REFERENCES dbo.CycleEmployees(Id),
  [State]         VARCHAR(20)    NOT NULL, -- draft | documented | acknowledged
  PlanVersion     INT            NOT NULL, -- إصدار الأهداف الذي رُوجع عليه
  MeetingDate     DATE           NULL,
  Gaps            NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_Midyear_Gaps DEFAULT (N''),
  CorrectivePlan  NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_Midyear_Plan DEFAULT (N''),
  OverallPrelim   INT            NULL, -- تقدير المدير المبدئي العام 1..5 (لا يُحتسب ولا يظهر للموظف — BR-MID-01)
  DocumentedBy    INT            NULL CONSTRAINT FK_Midyear_DocBy REFERENCES dbo.Users(Id),
  DocumentedAt    DATETIME2(0)   NULL,
  OnBehalfOfEmployeeId INT       NULL CONSTRAINT FK_Midyear_Behalf REFERENCES dbo.Employees(Id),
  AcknowledgedAt  DATETIME2(0)   NULL,
  EmployeeComment NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_Midyear_Comment DEFAULT (N''),
  CreatedAt       DATETIME2(0)   NOT NULL,
  UpdatedAt       DATETIME2(0)   NOT NULL,
  CONSTRAINT UQ_MidyearReviews UNIQUE (CycleEmployeeId),
  CONSTRAINT CK_Midyear_Overall CHECK (OverallPrelim IS NULL OR OverallPrelim BETWEEN 1 AND 5)
);

-- بنود المراجعة: لكل هدف أو معيار أداء أو جدارة الإنجاز حتى تاريخه والتقييم المبدئي
CREATE TABLE dbo.MidyearItems (
  Id        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_MidyearItems PRIMARY KEY,
  ReviewId  INT            NOT NULL CONSTRAINT FK_MidyearItems_Reviews REFERENCES dbo.MidyearReviews(Id),
  ItemType  VARCHAR(20)    NOT NULL, -- goal | standard | competency
  ItemKey   INT            NOT NULL, -- ترتيب الهدف، أو رقم المعيار، أو رقم الجدارة
  Title     NVARCHAR(MAX)  NOT NULL,
  Progress  NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_MidyearItems_Progress DEFAULT (N''),
  Rating    INT            NULL,
  CONSTRAINT UQ_MidyearItems UNIQUE (ReviewId, ItemType, ItemKey),
  CONSTRAINT CK_MidyearItems_Rating CHECK (Rating IS NULL OR Rating BETWEEN 1 AND 5)
);

-- تحديث أنشطة خطة التطوير (US-15)
CREATE TABLE dbo.MidyearDevUpdates (
  Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_MidyearDevUpdates PRIMARY KEY,
  ReviewId      INT            NOT NULL CONSTRAINT FK_MidyearDev_Reviews REFERENCES dbo.MidyearReviews(Id),
  DevSortOrder  INT            NOT NULL,
  Title         NVARCHAR(MAX)  NOT NULL,
  [Status]      VARCHAR(20)    NOT NULL, -- من القائمة dev_status
  ScheduleChange NVARCHAR(MAX) NOT NULL CONSTRAINT DF_MidyearDev_Change DEFAULT (N''),
  Justification NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_MidyearDev_Just DEFAULT (N''),
  CONSTRAINT UQ_MidyearDevUpdates UNIQUE (ReviewId, DevSortOrder)
);

-- إخطار الموظف بعدم إجراء المراجعة (US-17، BR-MID-03)
CREATE TABLE dbo.MidyearNotices (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_MidyearNotices PRIMARY KEY,
  CycleEmployeeId INT            NOT NULL CONSTRAINT FK_MidyearNotices_Records REFERENCES dbo.CycleEmployees(Id),
  Comment         NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_MidyearNotices_Comment DEFAULT (N''),
  CreatedAt       DATETIME2(0)   NOT NULL,
  CONSTRAINT UQ_MidyearNotices UNIQUE (CycleEmployeeId)
);

-- ملفات متابعة الأداء المنخفض (4.10): سرية بين المدير ومديره والموارد البشرية (BR-LOW-03)
CREATE TABLE dbo.LowPerfFiles (
  Id               INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_LowPerfFiles PRIMARY KEY,
  CycleEmployeeId  INT            NOT NULL CONSTRAINT FK_LowPerf_Records REFERENCES dbo.CycleEmployees(Id),
  [Trigger]        VARCHAR(20)    NOT NULL, -- midyear | final
  TriggerRating    INT            NOT NULL,
  [State]          VARCHAR(30)    NOT NULL, -- open | awaiting_plan_approval | in_followup | closed
  ImprovementAreas NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_LowPerf_Areas DEFAULT (N''),
  ImprovementPlan  NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_LowPerf_Plan DEFAULT (N''),
  PlanApprovedBy   INT            NULL CONSTRAINT FK_LowPerf_PlanBy REFERENCES dbo.Users(Id),
  PlanApprovedAt   DATETIME2(0)   NULL,
  Escalated        BIT            NOT NULL CONSTRAINT DF_LowPerf_Escalated DEFAULT (0), -- BR-LOW-02 (المرحلة الرابعة)
  Outcome          VARCHAR(30)    NULL, -- improved | escalated_action | other
  ClosedBy         INT            NULL CONSTRAINT FK_LowPerf_ClosedBy REFERENCES dbo.Users(Id),
  ClosedAt         DATETIME2(0)   NULL,
  CloseReason      NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_LowPerf_Close DEFAULT (N''),
  OpenedAt         DATETIME2(0)   NOT NULL
);
CREATE INDEX IX_LowPerf_Record ON dbo.LowPerfFiles (CycleEmployeeId);

CREATE TABLE dbo.LowPerfSessions (
  Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_LowPerfSessions PRIMARY KEY,
  FileId       INT            NOT NULL CONSTRAINT FK_LowPerfSessions_Files REFERENCES dbo.LowPerfFiles(Id),
  Kind         VARCHAR(20)    NOT NULL, -- formal | followup
  SessionDate  DATE           NOT NULL,
  Notes        NVARCHAR(MAX)  NOT NULL,
  Progress     VARCHAR(20)    NULL, -- improving | no_change | declining
  AuthorUserId INT            NOT NULL CONSTRAINT FK_LowPerfSessions_Users REFERENCES dbo.Users(Id),
  OnBehalfOfEmployeeId INT    NULL CONSTRAINT FK_LowPerfSessions_Behalf REFERENCES dbo.Employees(Id),
  CreatedAt    DATETIME2(0)   NOT NULL
);

INSERT INTO dbo.WfStates (Stage, Code, Name, Owner, SortOrder) VALUES
 ('midyear', 'not_started', N'لم تبدأ', 'manager', 1),
 ('midyear', 'draft', N'مسودة المدير', 'manager', 2),
 ('midyear', 'documented', N'موثقة', 'employee', 3),
 ('midyear', 'acknowledged', N'اطّلع الموظف', NULL, 4),
 ('lowperf', 'open', N'مفتوح — بانتظار الجلسة الرسمية والخطة', 'manager', 1),
 ('lowperf', 'awaiting_plan_approval', N'خطة التحسين بانتظار الاعتماد', 'next_level', 2),
 ('lowperf', 'in_followup', N'قيد المتابعة', 'manager', 3),
 ('lowperf', 'closed', N'مغلق', NULL, 4);
INSERT INTO dbo.WfTransitions (Stage, Action, FromState, ToState, Actor, RequiresReason, Name) VALUES
 ('midyear', 'save', 'not_started', 'draft', 'manager', 0, N'حفظ مسودة المراجعة'),
 ('midyear', 'save', 'draft', 'draft', 'manager', 0, N'حفظ مسودة المراجعة'),
 ('midyear', 'document', 'not_started', 'documented', 'manager', 0, N'توثيق المراجعة'),
 ('midyear', 'document', 'draft', 'documented', 'manager', 0, N'توثيق المراجعة'),
 ('midyear', 'document', 'documented', 'documented', 'manager', 0, N'تحديث المراجعة الموثقة'),
 ('midyear', 'acknowledge', 'documented', 'acknowledged', 'employee', 0, N'اطلاع الموظف'),
 ('midyear', 'reopen', 'acknowledged', 'documented', 'specialist', 1, N'إعادة فتح المراجعة'),
 ('lowperf', 'submit_plan', 'open', 'awaiting_plan_approval', 'manager', 0, N'رفع خطة التحسين للاعتماد'),
 ('lowperf', 'approve_plan', 'awaiting_plan_approval', 'in_followup', 'next_level', 0, N'اعتماد خطة التحسين'),
 ('lowperf', 'return_plan', 'awaiting_plan_approval', 'open', 'next_level', 1, N'إعادة خطة التحسين للمدير'),
 ('lowperf', 'close', 'in_followup', 'closed', 'manager', 1, N'إغلاق الملف');

INSERT INTO dbo.NotificationTemplates (Code, Title, Body) VALUES
 ('NT-01M', N'بدء المراجعة نصف السنوية', N'بدأت المراجعة نصف السنوية لدورة {cycle}. يوثّق المدير المباشر المراجعة قبل {due}.'),
 ('NT-MIDD', N'وُثّقت مراجعتك نصف السنوية', N'وثّق {author} مراجعتك نصف السنوية في دورة {cycle}. اطّلع عليها وأكّد الاطلاع.'),
 ('NT-MIDA', N'اطّلع الموظف على المراجعة', N'اطّلع {employee} على مراجعته نصف السنوية. {note}'),
 ('NT-MIDX', N'تذكير بالمراجعة نصف السنوية', N'لم تُوثَّق المراجعة نصف السنوية لـ {employee} بعد، وآخر موعد {due}.'),
 ('NT-06', N'إخطار بعدم إجراء المراجعة نصف السنوية', N'أخطر {employee} بعدم إجراء مراجعته نصف السنوية في دورة {cycle}. {note}'),
 ('NT-07', N'فتح ملف متابعة أداء منخفض', N'فُتح ملف متابعة أداء منخفض لـ {employee} بعد تقييم {source} {rating}. تُشترط جلسة رسمية مفصلة موثقة وخطة تحسين.'),
 ('NT-07M', N'تذكير بجلسة متابعة الأداء', N'لم تُسجَّل جلسة متابعة لملف {employee} منذ {days} يوماً. وثّق جلسة المتابعة الشهرية.'),
 ('NT-07P', N'خطة تحسين بانتظار اعتمادك', N'رفع {author} خطة تحسين أداء {employee} لاعتمادك.'),
 ('NT-07D', N'قرار خطة التحسين', N'{decision} خطة تحسين أداء {employee}. {note}');
