-- المرحلة الخامسة: المعايرة (PR-07) واعتماد النتائج وإبلاغها (PR-08)، وتصعيد الأداء المنخفض (BR-LOW-02).

-- نموذج التصنيف الإجباري للدورة (US-22، BR-CAB-02): الحدود القصوى ومبرراتها، يوصي به النائب ويعتمده الرئيس التنفيذي
ALTER TABLE dbo.CycleSettings ADD
  Max5Pct DECIMAL(9,4) NOT NULL CONSTRAINT DF_CycleSettings_Max5 DEFAULT (20),
  Max4Pct DECIMAL(9,4) NOT NULL CONSTRAINT DF_CycleSettings_Max4 DEFAULT (35),
  Max12Pct DECIMAL(9,4) NOT NULL CONSTRAINT DF_CycleSettings_Max12 DEFAULT (10),
  ModelJustification NVARCHAR(MAX) NOT NULL CONSTRAINT DF_CycleSettings_ModelJust DEFAULT (N''),
  ModelState VARCHAR(20) NOT NULL CONSTRAINT DF_CycleSettings_ModelState DEFAULT ('draft'), -- draft | recommended | approved
  ModelRecommendedBy INT NULL, ModelRecommendedAt DATETIME2(0) NULL, ModelApprovedBy INT NULL, ModelApprovedAt DATETIME2(0) NULL;

-- التقييم بعد المعايرة والنتيجة النهائية واجتماع النتيجة، مع بقاء التقييم الأولي ونسبته (BR-CAB-06)
ALTER TABLE dbo.YearendReviews ADD
  CalibratedRating INT NULL, CalibReason NVARCHAR(MAX) NOT NULL CONSTRAINT DF_Yearend_CalibReason DEFAULT (N''),
  CalibCriterion VARCHAR(30) NULL, CalibratedBy INT NULL, CalibratedAt DATETIME2(0) NULL,
  FinalRating INT NULL, FinalApprovedAt DATETIME2(0) NULL,
  NotifiedAt DATETIME2(0) NULL, -- تاريخ الإبلاغ؛ منه تبدأ مهلة التظلم (BR-REL-01)
  MeetingDate DATE NULL, MeetingDiffReason NVARCHAR(MAX) NOT NULL CONSTRAINT DF_Yearend_MeetDiff DEFAULT (N''),
  MeetingDevSummary NVARCHAR(MAX) NOT NULL CONSTRAINT DF_Yearend_MeetDev DEFAULT (N''), MeetingBy INT NULL, MeetingAt DATETIME2(0) NULL,
  ResultAckAt DATETIME2(0) NULL;

-- إجراء التصعيد بعد دورتين متتاليتين بتقييم 1 أو 2 (BR-LOW-02، BR-LOW-03)
ALTER TABLE dbo.LowPerfFiles ADD
  EscalatedAt DATETIME2(0) NULL, PriorRating INT NULL,
  [Action] VARCHAR(30) NULL, ActionNote NVARCHAR(MAX) NOT NULL CONSTRAINT DF_LowPerf_ActionNote DEFAULT (N''),
  ActionBy INT NULL, ActionAt DATETIME2(0) NULL;
GO

-- وحدات المعايرة (BR-CAB-03): مفاتيح النطاق sector:{id} أو exec:{id} أو ceo
CREATE TABLE dbo.CalUnits (
  Id        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CalUnits PRIMARY KEY,
  CycleId   INT            NOT NULL CONSTRAINT FK_CalUnits_Cycles REFERENCES dbo.Cycles(Id),
  Name      NVARCHAR(200)  NOT NULL,
  [State]   VARCHAR(20)    NOT NULL CONSTRAINT DF_CalUnits_State DEFAULT ('draft'), -- draft | in_session | closed
  Extra4    INT            NOT NULL CONSTRAINT DF_CalUnits_Extra4 DEFAULT (0), -- مقاعد شاغرة أعاد الرئيس التنفيذي توزيعها (US-26)
  Extra5    INT            NOT NULL CONSTRAINT DF_CalUnits_Extra5 DEFAULT (0),
  StartedAt DATETIME2(0)   NULL,
  ClosedAt  DATETIME2(0)   NULL,
  ClosedBy  INT            NULL,
  Minutes   NVARCHAR(MAX)  NULL, -- محضر المعايرة (BR-CAB-07)
  CreatedAt DATETIME2(0)   NOT NULL
);
CREATE TABLE dbo.CalUnitScopes (
  UnitId   INT          NOT NULL CONSTRAINT FK_CalUnitScopes_Units REFERENCES dbo.CalUnits(Id),
  ScopeKey VARCHAR(30)  NOT NULL,
  CONSTRAINT PK_CalUnitScopes PRIMARY KEY (UnitId, ScopeKey)
);
CREATE TABLE dbo.CalUnitTeam (
  UnitId INT          NOT NULL CONSTRAINT FK_CalUnitTeam_Units REFERENCES dbo.CalUnits(Id),
  UserId INT          NOT NULL CONSTRAINT FK_CalUnitTeam_Users REFERENCES dbo.Users(Id),
  [Role] VARCHAR(10)  NOT NULL, -- chair | member | hr
  CONSTRAINT PK_CalUnitTeam PRIMARY KEY (UnitId, UserId)
);
-- توزيع مقاعد الوحدة على الإدارات بمبررات (US-24)
CREATE TABLE dbo.CalUnitDeptSeats (
  UnitId        INT            NOT NULL CONSTRAINT FK_CalUnitDeptSeats_Units REFERENCES dbo.CalUnits(Id),
  ExecDeptId    INT            NOT NULL,
  Seats4        INT            NOT NULL,
  Seats5        INT            NOT NULL,
  Justification NVARCHAR(MAX)  NOT NULL,
  CONSTRAINT PK_CalUnitDeptSeats PRIMARY KEY (UnitId, ExecDeptId)
);

-- اعتماد النتائج ونشرها (PR-08)
CREATE TABLE dbo.CycleRelease (
  CycleId              INT            NOT NULL CONSTRAINT PK_CycleRelease PRIMARY KEY CONSTRAINT FK_CycleRelease_Cycles REFERENCES dbo.Cycles(Id),
  [State]              VARCHAR(20)    NOT NULL, -- draft | recommended | approved
  RecommendedBy        INT            NULL,
  RecommendedAt        DATETIME2(0)   NULL,
  RecommendNote        NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_CycleRelease_Note DEFAULT (N''),
  ApprovedBy           INT            NULL,
  ApprovedAt           DATETIME2(0)   NULL,
  PublishedManagersAt  DATETIME2(0)   NULL,
  EmployeesPublishOn   DATE           NULL,
  PublishedEmployeesAt DATETIME2(0)   NULL
);
CREATE TABLE dbo.ReleaseRewards (
  CycleId   INT          NOT NULL CONSTRAINT FK_ReleaseRewards_Cycles REFERENCES dbo.Cycles(Id),
  Rating    INT          NOT NULL,
  BonusPct  DECIMAL(9,4) NOT NULL,
  RaisePct  DECIMAL(9,4) NOT NULL,
  CONSTRAINT PK_ReleaseRewards PRIMARY KEY (CycleId, Rating)
);

-- نتائج الدورات السابقة المستوردة (NFR-09، AC-20)
CREATE TABLE dbo.PriorResults (
  EmployeeId  INT          NOT NULL CONSTRAINT FK_PriorResults_Employees REFERENCES dbo.Employees(Id),
  [Year]      INT          NOT NULL,
  FinalRating INT          NOT NULL,
  Source      NVARCHAR(200) NOT NULL,
  CONSTRAINT PK_PriorResults PRIMARY KEY (EmployeeId, [Year]),
  CONSTRAINT CK_PriorResults_Rating CHECK (FinalRating BETWEEN 1 AND 5)
);

INSERT INTO dbo.WfStates (Stage, Code, Name, Owner, SortOrder) VALUES
 ('calunit', 'draft', N'قيد الإعداد', 'specialist', 1),
 ('calunit', 'in_session', N'قيد المعايرة', 'team', 2),
 ('calunit', 'closed', N'معايَر — المحضر موثق', NULL, 3),
 ('release', 'draft', N'قيد الإعداد', 'specialist', 1),
 ('release', 'recommended', N'موصى به — بانتظار الرئيس التنفيذي', 'ceo', 2),
 ('release', 'approved', N'معتمد ومقفل', NULL, 3);

INSERT INTO dbo.ListItems (ListCode, Code, Name, SortOrder, IsActive) VALUES
 ('esc_action', 'another_chance', N'فرصة أخرى بخطة محددة المدة', 1, 1),
 ('esc_action', 'transfer', N'النقل لوظيفة أخرى', 2, 1),
 ('esc_action', 'sanctions', N'الجزاءات وفق نظام العمل', 3, 1),
 ('esc_action', 'termination_study', N'دراسة إنهاء العلاقة التعاقدية', 4, 1);

INSERT INTO dbo.NotificationTemplates (Code, Title, Body) VALUES
 ('NT-09', N'بدء معايرة وحدتك', N'بدأت معايرة وحدة «{unit}» في دورة {cycle}. راجع المرشحين وأدلتهم.'),
 ('NT-RELM', N'نُشرت نتائج فريقك', N'نُشرت النتائج النهائية المعتمدة لدورة {cycle} للمدراء. ناقش أداء الإدارة مع فريقك قبل النشر للموظفين، ثم وثّق اجتماع النتيجة مع كل موظف.'),
 ('NT-REL', N'نتيجتك النهائية متاحة', N'نتيجتك النهائية لدورة {cycle} متاحة الآن في النظام. اطّلع عليها وأكّد الاطلاع؛ ويبدأ من اليوم عدّ مهلة التظلم.'),
 ('NT-RELX', N'اجتماع النتيجة لم يُوثَّق', N'لم يُوثَّق اجتماع النتيجة مع {employee} بعد مرور {days} أيام عمل من الاعتماد (BR-REL-02).'),
 ('NT-LPE', N'تصعيد ملف متابعة أداء', N'صُعّد ملف متابعة أداء {employee} بعد تقييم نهائي {rating} للدورة الثانية على التوالي (BR-LOW-02). اختر الإجراء.');
