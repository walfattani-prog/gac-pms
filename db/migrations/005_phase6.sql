-- المرحلة السادسة: التظلم (PR-09)، والحالات الخاصة (PR-11)، والتقارير (القسم 8).

-- لجنة التظلمات للدورة: رئيس وأعضاء وأمين (BR-ROL-04)
CREATE TABLE dbo.GrievanceCommittee (
  CycleId INT          NOT NULL CONSTRAINT FK_GrvCommittee_Cycles REFERENCES dbo.Cycles(Id),
  UserId  INT          NOT NULL CONSTRAINT FK_GrvCommittee_Users REFERENCES dbo.Users(Id),
  [Role]  VARCHAR(10)  NOT NULL, -- chair | member | secretary
  CONSTRAINT PK_GrievanceCommittee PRIMARY KEY (CycleId, UserId)
);

-- محاضر اللجنة ترفع للرئيس التنفيذي (US-33، US-34)
CREATE TABLE dbo.GrievanceMinutes (
  Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_GrievanceMinutes PRIMARY KEY,
  CycleId     INT            NOT NULL CONSTRAINT FK_GrvMinutes_Cycles REFERENCES dbo.Cycles(Id),
  [State]     VARCHAR(20)    NOT NULL, -- submitted | approved
  Content     NVARCHAR(MAX)  NOT NULL,
  SubmittedBy INT            NOT NULL,
  SubmittedAt DATETIME2(0)   NOT NULL,
  ApprovedBy  INT            NULL,
  ApprovedAt  DATETIME2(0)   NULL
);

-- طلب تظلم واحد لكل موظف في الدورة (BR-GRV-01)
CREATE TABLE dbo.Grievances (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Grievances PRIMARY KEY,
  CycleEmployeeId INT            NOT NULL CONSTRAINT FK_Grievances_Records REFERENCES dbo.CycleEmployees(Id),
  [State]         VARCHAR(20)    NOT NULL, -- submitted | returned | referred | recommended | in_minutes | accepted | rejected
  Declaration     BIT            NOT NULL,
  OriginalRating  INT            NOT NULL,
  SubmittedAt     DATETIME2(0)   NOT NULL,
  ReturnNote      NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_Grv_Return DEFAULT (N''),
  ReferredBy      INT            NULL,
  ReferredAt      DATETIME2(0)   NULL,
  CommitteeView   NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_Grv_View DEFAULT (N''),
  Recommendation  VARCHAR(10)    NULL, -- accept | reject
  ProposedRating  INT            NULL,
  RecommendedBy   INT            NULL,
  RecommendedAt   DATETIME2(0)   NULL,
  MinutesId       INT            NULL CONSTRAINT FK_Grv_Minutes REFERENCES dbo.GrievanceMinutes(Id),
  DecidedRating   INT            NULL,
  DecidedAt       DATETIME2(0)   NULL,
  NotifiedAt      DATETIME2(0)   NULL,
  CONSTRAINT UQ_Grievances UNIQUE (CycleEmployeeId)
);

CREATE TABLE dbo.GrievanceItems (
  Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_GrievanceItems PRIMARY KEY,
  GrievanceId   INT            NOT NULL CONSTRAINT FK_GrvItems_Grievances REFERENCES dbo.Grievances(Id),
  ItemType      VARCHAR(20)    NOT NULL, -- goal | standard | competency
  ItemKey       INT            NOT NULL,
  Title         NVARCHAR(MAX)  NOT NULL,
  Justification NVARCHAR(MAX)  NOT NULL,
  Example       NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_GrvItems_Example DEFAULT (N'')
);

CREATE TABLE dbo.GrievanceAttachments (
  Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_GrievanceAttachments PRIMARY KEY,
  GrievanceId INT            NOT NULL CONSTRAINT FK_GrvAttachments_Grievances REFERENCES dbo.Grievances(Id),
  FileName    NVARCHAR(260)  NOT NULL,
  ContentType VARCHAR(100)   NOT NULL,
  SizeBytes   INT            NOT NULL,
  Content     VARBINARY(MAX) NOT NULL,
  UploadedAt  DATETIME2(0)   NOT NULL
);

-- اجتماعات اللجنة ومقابلاتها ومرئياتها لكل طلب (US-33)
CREATE TABLE dbo.GrievanceNotes (
  Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_GrievanceNotes PRIMARY KEY,
  GrievanceId  INT            NOT NULL CONSTRAINT FK_GrvNotes_Grievances REFERENCES dbo.Grievances(Id),
  Kind         VARCHAR(20)    NOT NULL, -- meeting | interview | note
  NoteDate     DATE           NOT NULL,
  [Text]       NVARCHAR(MAX)  NOT NULL,
  AuthorUserId INT            NOT NULL,
  CreatedAt    DATETIME2(0)   NOT NULL
);

-- تصحيح النتيجة بعد التظلم يُرسل لنظام الرواتب بحركة تصحيحية (BR-GRV-06)
ALTER TABLE dbo.YearendReviews ADD GrievanceRating INT NULL, GrievanceAt DATETIME2(0) NULL;
-- الحالات الخاصة: أيام العمل الفعلية وما يترتب عليها
ALTER TABLE dbo.CycleEmployees ADD WorkedDays INT NULL, Frozen BIT NOT NULL CONSTRAINT DF_CycleEmployees_Frozen DEFAULT (0);
GO

-- وقائع الحالات الخاصة المسجلة بقرار ومرفق (PR-11)
CREATE TABLE dbo.SpecialCaseEvents (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SpecialCaseEvents PRIMARY KEY,
  CycleEmployeeId INT            NOT NULL CONSTRAINT FK_SCEvents_Records REFERENCES dbo.CycleEmployees(Id),
  Code            VARCHAR(10)    NOT NULL, -- SC-04 .. SC-14 والنوع sick لأيام الإجازة المرضية
  StartDate       DATE           NULL,
  EndDate         DATE           NULL,
  [Days]          INT            NULL,
  DecisionNo      NVARCHAR(100)  NOT NULL,
  Note            NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_SCEvents_Note DEFAULT (N''),
  Data            NVARCHAR(MAX)  NULL,
  CreatedBy       INT            NOT NULL,
  CreatedAt       DATETIME2(0)   NOT NULL,
  IsCancelled     BIT            NOT NULL CONSTRAINT DF_SCEvents_Cancelled DEFAULT (0)
);
CREATE INDEX IX_SCEvents_Record ON dbo.SpecialCaseEvents (CycleEmployeeId);

-- مهام المدير المفتوحة آلياً (اجتماع قبل الإجازة وبعدها، ملخص الأداء عند تغيير الوظيفة، اجتماع مراجعة الأهداف)
CREATE TABLE dbo.ManagerTasks (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ManagerTasks PRIMARY KEY,
  CycleEmployeeId INT            NOT NULL CONSTRAINT FK_ManagerTasks_Records REFERENCES dbo.CycleEmployees(Id),
  AssigneeId      INT            NOT NULL CONSTRAINT FK_ManagerTasks_Employees REFERENCES dbo.Employees(Id),
  Kind            VARCHAR(30)    NOT NULL, -- pre_leave | post_leave | handover_summary | goals_review
  Title           NVARCHAR(400)  NOT NULL,
  DueDate         DATE           NULL,
  EventId         INT            NULL CONSTRAINT FK_ManagerTasks_Events REFERENCES dbo.SpecialCaseEvents(Id),
  DoneAt          DATETIME2(0)   NULL,
  DoneBy          INT            NULL,
  Outcome         NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_ManagerTasks_Outcome DEFAULT (N''),
  CreatedAt       DATETIME2(0)   NOT NULL
);

INSERT INTO dbo.Roles (Code, Name, Description, SortOrder)
SELECT 'committee', N'لجنة التظلمات', N'أعضاء لجنة التظلمات يرون الطلبات المحالة إليهم فقط', 90 WHERE NOT EXISTS (SELECT 1 FROM dbo.Roles WHERE Code = 'committee');

INSERT INTO dbo.WfStates (Stage, Code, Name, Owner, SortOrder) VALUES
 ('grievance', 'submitted', N'مقدّم — بانتظار التحقق', 'specialist', 1),
 ('grievance', 'returned', N'مُعاد للموظف للاستكمال', 'employee', 2),
 ('grievance', 'referred', N'محال للجنة', 'committee', 3),
 ('grievance', 'recommended', N'أوصت اللجنة', 'committee', 4),
 ('grievance', 'in_minutes', N'في محضر بانتظار الرئيس التنفيذي', 'ceo', 5),
 ('grievance', 'accepted', N'مقبول', NULL, 6),
 ('grievance', 'rejected', N'مرفوض', NULL, 7);

INSERT INTO dbo.NotificationTemplates (Code, Title, Body) VALUES
 ('NT-GRVS', N'طلب تظلم جديد', N'قدّم {employee} طلب تظلم على نتيجته النهائية لدورة {cycle}. تحقق من اكتماله.'),
 ('NT-GRVR', N'أُعيد طلب التظلم للاستكمال', N'أُعيد طلب تظلمك للاستكمال: {note}'),
 ('NT-GRVC', N'طلب تظلم محال للجنة', N'أُحيل طلب تظلم {employee} إلى لجنة التظلمات.'),
 ('NT-GRVM', N'محضر لجنة التظلمات بانتظار اعتمادك', N'رفعت لجنة التظلمات محضراً فيه {count} طلبات لاعتمادك.'),
 ('NT-GRVD', N'قرار التظلم', N'صدر قرار التظلم على نتيجة {employee} لدورة {cycle}: {decision}.'),
 ('NT-GRVX', N'اقتراب مهلة محضر التظلمات', N'تنتهي مهلة رفع محضر التظلمات للرئيس التنفيذي في {due} (BR-GRV-03).'),
 ('NT-TASK', N'مهمة جديدة', N'{title} — {employee}{due}');
