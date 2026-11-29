-- نظام الأداء السنوي — الهيئة العامة للمنافسة
-- مخطط SQL Server للمرحلة الأولى: الهيكل والأشخاص، إعدادات الدورة، المكتبات والبنوك، سجل أداء الموظف (التخطيط)، سير العمل والتدقيق.
-- يُنفَّذ ويُتحقق منه على SQL Server في مسار البناء الآلي (GitHub Actions) عند كل تعديل.
-- قاعدة عامة: كل ما يتغير بقرار من صاحب الصلاحية مخزَّن هنا لا مبرمج، ولا يُحذف سجل بل يُعطَّل.

------------------------------------------------------------------
-- 1. الهيكل والأشخاص
------------------------------------------------------------------
CREATE TABLE dbo.Sectors (
  Id   INT           NOT NULL CONSTRAINT PK_Sectors PRIMARY KEY,
  Name NVARCHAR(200) NOT NULL
);

CREATE TABLE dbo.ExecDepts (
  Id        INT           NOT NULL CONSTRAINT PK_ExecDepts PRIMARY KEY,
  SectorId  INT           NOT NULL CONSTRAINT FK_ExecDepts_Sectors REFERENCES dbo.Sectors(Id),
  Name      NVARCHAR(200) NOT NULL CONSTRAINT UQ_ExecDepts_Name UNIQUE,
  ShortName NVARCHAR(120) NOT NULL,
  SortOrder INT           NOT NULL
);

CREATE TABLE dbo.Departments (
  Id         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Departments PRIMARY KEY,
  ExecDeptId INT           NOT NULL CONSTRAINT FK_Departments_ExecDepts REFERENCES dbo.ExecDepts(Id),
  Name       NVARCHAR(200) NOT NULL,
  IsActive   BIT           NOT NULL CONSTRAINT DF_Departments_IsActive DEFAULT (1),
  SortOrder  INT           NOT NULL CONSTRAINT DF_Departments_SortOrder DEFAULT (0),
  CONSTRAINT UQ_Departments_Name UNIQUE (ExecDeptId, Name)
);

-- سلّم الدرجات تُدخله الموارد البشرية؛ الترتيب (Rank) يحدد «الدرجة الثالثة فما دون» (BR-LCH-02).
CREATE TABLE dbo.Grades (
  Code     NVARCHAR(40)  NOT NULL CONSTRAINT PK_Grades PRIMARY KEY,
  [Rank]   INT           NOT NULL,
  Name     NVARCHAR(100) NOT NULL,
  IsActive BIT           NOT NULL CONSTRAINT DF_Grades_IsActive DEFAULT (1)
);

-- الموظف: المرجع لبياناته ملف الموارد البشرية. الأدوار فوق القطاع (النائب، الرئيس التنفيذي) موظفون بلا إدارة تنفيذية.
-- لا يُخزَّن رقم الهوية الوطنية؛ المعرّف هو الرقم الوظيفي.
CREATE TABLE dbo.Employees (
  Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Employees PRIMARY KEY,
  EmployeeNo    NVARCHAR(40)   NOT NULL CONSTRAINT UQ_Employees_No UNIQUE,
  FullName      NVARCHAR(200)  NOT NULL,
  Email         NVARCHAR(256)  NOT NULL CONSTRAINT DF_Employees_Email DEFAULT (N''),
  JobTitle      NVARCHAR(200)  NOT NULL CONSTRAINT DF_Employees_JobTitle DEFAULT (N''),
  GradeCode     NVARCHAR(40)   NULL CONSTRAINT FK_Employees_Grades REFERENCES dbo.Grades(Code),
  SectorId      INT            NULL CONSTRAINT FK_Employees_Sectors REFERENCES dbo.Sectors(Id),
  ExecDeptId    INT            NULL CONSTRAINT FK_Employees_ExecDepts REFERENCES dbo.ExecDepts(Id),
  DepartmentId  INT            NULL CONSTRAINT FK_Employees_Departments REFERENCES dbo.Departments(Id),
  ManagerId     INT            NULL CONSTRAINT FK_Employees_Manager REFERENCES dbo.Employees(Id),  -- المدير المباشر (المشرف إن وُجد)
  HireDate      DATE           NULL,
  -- active | ended | seconded_out (معار) | seconded_in (مستعار) | study (تفرغ) | trainee
  ServiceStatus VARCHAR(20)    NOT NULL CONSTRAINT DF_Employees_Status DEFAULT ('active'),
  IsPlaceholder BIT            NOT NULL CONSTRAINT DF_Employees_Placeholder DEFAULT (0), -- حساب دور مفترض (الرئيس التنفيذي في التجربة)
  IsActive      BIT            NOT NULL CONSTRAINT DF_Employees_IsActive DEFAULT (1),
  CreatedAt     DATETIME2(0)   NOT NULL CONSTRAINT DF_Employees_CreatedAt DEFAULT (SYSUTCDATETIME()),
  UpdatedAt     DATETIME2(0)   NOT NULL CONSTRAINT DF_Employees_UpdatedAt DEFAULT (SYSUTCDATETIME()),
  CONSTRAINT CK_Employees_Status CHECK (ServiceStatus IN ('active','ended','seconded_out','seconded_in','study','trainee'))
);
CREATE INDEX IX_Employees_Manager ON dbo.Employees (ManagerId);
CREATE INDEX IX_Employees_ExecDept ON dbo.Employees (ExecDeptId);

-- أدوار النظام المسندة صراحة. أدوار الموظف والمدير ومدير المدير تُستمد من الهيكل ولا تُسند.
CREATE TABLE dbo.Roles (
  Code        VARCHAR(20)   NOT NULL CONSTRAINT PK_Roles PRIMARY KEY,
  Name        NVARCHAR(100) NOT NULL,
  Description NVARCHAR(400) NOT NULL,
  SortOrder   INT           NOT NULL
);

-- كلمة المرور مشفّرة فقط. عند الربط مع Active Directory يُستخدم AdObjectId ويُهمل PasswordHash.
CREATE TABLE dbo.Users (
  Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Users PRIMARY KEY,
  Email        NVARCHAR(256) NOT NULL CONSTRAINT UQ_Users_Email UNIQUE,
  DisplayName  NVARCHAR(200) NOT NULL,
  PasswordHash NVARCHAR(400) NULL,
  AdObjectId   NVARCHAR(100) NULL,
  EmployeeId   INT           NULL CONSTRAINT FK_Users_Employees REFERENCES dbo.Employees(Id),
  MustChangePassword BIT    NOT NULL CONSTRAINT DF_Users_MustChange DEFAULT (0),
  IsActive     BIT           NOT NULL CONSTRAINT DF_Users_IsActive DEFAULT (1),
  CreatedAt    DATETIME2(0)  NOT NULL CONSTRAINT DF_Users_CreatedAt DEFAULT (SYSUTCDATETIME())
);
CREATE UNIQUE INDEX UX_Users_Employee ON dbo.Users (EmployeeId) WHERE EmployeeId IS NOT NULL;

CREATE TABLE dbo.UserRoles (
  UserId   INT         NOT NULL CONSTRAINT FK_UserRoles_Users REFERENCES dbo.Users(Id),
  RoleCode VARCHAR(20) NOT NULL CONSTRAINT FK_UserRoles_Roles REFERENCES dbo.Roles(Code),
  CONSTRAINT PK_UserRoles PRIMARY KEY (UserId, RoleCode)
);

-- التفويض المؤقت (BR-ROL-05): ينوب المفوَّض إليه عن المفوِّض في كل إجراءاته خلال الفترة، ويُسجَّل اسمه.
CREATE TABLE dbo.Delegations (
  Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Delegations PRIMARY KEY,
  FromEmployeeId INT            NOT NULL CONSTRAINT FK_Delegations_From REFERENCES dbo.Employees(Id),
  ToEmployeeId   INT            NOT NULL CONSTRAINT FK_Delegations_To REFERENCES dbo.Employees(Id),
  StartDate      DATE           NOT NULL,
  EndDate        DATE           NOT NULL,
  Reason         NVARCHAR(400)  NOT NULL,
  IsCancelled    BIT            NOT NULL CONSTRAINT DF_Delegations_Cancelled DEFAULT (0),
  CreatedBy      INT            NOT NULL CONSTRAINT FK_Delegations_Users REFERENCES dbo.Users(Id),
  CreatedAt      DATETIME2(0)   NOT NULL CONSTRAINT DF_Delegations_CreatedAt DEFAULT (SYSUTCDATETIME()),
  CONSTRAINT CK_Delegations_Dates CHECK (EndDate >= StartDate),
  CONSTRAINT CK_Delegations_Self CHECK (FromEmployeeId <> ToEmployeeId)
);

-- العطل الرسمية؛ أيام العمل من الأحد إلى الخميس عدا هذه التواريخ (NFR-02).
CREATE TABLE dbo.Holidays (
  [Date] DATE          NOT NULL CONSTRAINT PK_Holidays PRIMARY KEY,
  Name   NVARCHAR(100) NOT NULL
);

------------------------------------------------------------------
-- 2. المكتبات والقوائم (عامة، تُفعَّل وتُعطَّل ولا تُحذف)
------------------------------------------------------------------
CREATE TABLE dbo.Competencies (
  Id         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Competencies PRIMARY KEY,
  Kind       VARCHAR(20)    NOT NULL, -- core | leadership | technical
  Name       NVARCHAR(200)  NOT NULL CONSTRAINT UQ_Competencies_Name UNIQUE,
  Definition NVARCHAR(1000) NOT NULL,
  SortOrder  INT            NOT NULL,
  IsActive   BIT            NOT NULL CONSTRAINT DF_Competencies_IsActive DEFAULT (1),
  CONSTRAINT CK_Competencies_Kind CHECK (Kind IN ('core','leadership','technical'))
);

CREATE TABLE dbo.CompetencyElements (
  Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CompetencyElements PRIMARY KEY,
  CompetencyId INT           NOT NULL CONSTRAINT FK_CompetencyElements_Competencies REFERENCES dbo.Competencies(Id),
  Name         NVARCHAR(200) NOT NULL,
  SortOrder    INT           NOT NULL,
  IsActive     BIT           NOT NULL CONSTRAINT DF_CompetencyElements_IsActive DEFAULT (1),
  CONSTRAINT UQ_CompetencyElements UNIQUE (CompetencyId, Name)
);

-- المؤشر السلوكي لكل عنصر في كل مستوى إتقان من 1 (مبتدئ) إلى 4 (متقدم) — BR-CFG-05.
CREATE TABLE dbo.ElementIndicators (
  ElementId INT            NOT NULL CONSTRAINT FK_ElementIndicators_Elements REFERENCES dbo.CompetencyElements(Id),
  Mastery   TINYINT        NOT NULL,
  [Text]    NVARCHAR(1000) NOT NULL,
  CONSTRAINT PK_ElementIndicators PRIMARY KEY (ElementId, Mastery),
  CONSTRAINT CK_ElementIndicators_Mastery CHECK (Mastery BETWEEN 1 AND 4)
);

CREATE TABLE dbo.PerfStandards (
  Id        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PerfStandards PRIMARY KEY,
  Name      NVARCHAR(200) NOT NULL CONSTRAINT UQ_PerfStandards_Name UNIQUE,
  SortOrder INT           NOT NULL,
  IsActive  BIT           NOT NULL CONSTRAINT DF_PerfStandards_IsActive DEFAULT (1)
);

CREATE TABLE dbo.PerfStandardLevels (
  StandardId INT           NOT NULL CONSTRAINT FK_PerfStandardLevels_Standards REFERENCES dbo.PerfStandards(Id),
  [Level]    TINYINT       NOT NULL,
  [Text]     NVARCHAR(500) NOT NULL,
  CONSTRAINT PK_PerfStandardLevels PRIMARY KEY (StandardId, [Level]),
  CONSTRAINT CK_PerfStandardLevels_Level CHECK ([Level] BETWEEN 1 AND 5)
);

-- تسميات المقاييس وتعريفاتها (BR-CFG-10): goal | qual | standard | competency | final | mastery
CREATE TABLE dbo.ScaleLabels (
  ScaleCode   VARCHAR(20)   NOT NULL,
  [Level]     TINYINT       NOT NULL,
  Name        NVARCHAR(100) NOT NULL,
  Description NVARCHAR(600) NOT NULL CONSTRAINT DF_ScaleLabels_Description DEFAULT (N''),
  CONSTRAINT PK_ScaleLabels PRIMARY KEY (ScaleCode, [Level])
);

-- القوائم المنسدلة: dev_method | dev_priority | dev_status | action | tiebreak | target_type
CREATE TABLE dbo.ListItems (
  ListCode  VARCHAR(20)   NOT NULL,
  Code      VARCHAR(30)   NOT NULL,
  Name      NVARCHAR(200) NOT NULL,
  SortOrder INT           NOT NULL,
  IsActive  BIT           NOT NULL CONSTRAINT DF_ListItems_IsActive DEFAULT (1),
  CONSTRAINT PK_ListItems PRIMARY KEY (ListCode, Code)
);

------------------------------------------------------------------
-- 3. إعدادات الدورة (تُنسخ من السابقة وتُقفل بعد فتح التخطيط — BR-CFG-01 إلى BR-CFG-11)
------------------------------------------------------------------
CREATE TABLE dbo.Cycles (
  Id         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Cycles PRIMARY KEY,
  [Year]     INT           NOT NULL CONSTRAINT UQ_Cycles_Year UNIQUE,
  Name       NVARCHAR(100) NOT NULL,
  StartDate  DATE          NOT NULL,
  EndDate    DATE          NOT NULL,                       -- نهاية الدورة شاملة إعلان النتائج (31 يناير التالي)
  [Status]   VARCHAR(20)   NOT NULL CONSTRAINT DF_Cycles_Status DEFAULT ('draft'), -- draft | open | closed
  IsArchive  BIT           NOT NULL CONSTRAINT DF_Cycles_Archive DEFAULT (0),      -- دورة سابقة مستوردة للعرض فقط
  CopiedFrom INT           NULL CONSTRAINT FK_Cycles_Copied REFERENCES dbo.Cycles(Id),
  LaunchedAt DATETIME2(0)  NULL,
  LaunchedBy INT           NULL CONSTRAINT FK_Cycles_LaunchedBy REFERENCES dbo.Users(Id),
  CreatedAt  DATETIME2(0)  NOT NULL CONSTRAINT DF_Cycles_CreatedAt DEFAULT (SYSUTCDATETIME()),
  CONSTRAINT CK_Cycles_Status CHECK ([Status] IN ('draft','open','closed')),
  CONSTRAINT CK_Cycles_Dates CHECK (EndDate > StartDate)
);

CREATE TABLE dbo.CyclePhases (
  CycleId   INT          NOT NULL CONSTRAINT FK_CyclePhases_Cycles REFERENCES dbo.Cycles(Id),
  Code      VARCHAR(20)  NOT NULL, -- planning | checkin1 | midyear | checkin2 | yearend | calibration | release | grievance
  Name      NVARCHAR(100) NOT NULL,
  OpensOn   DATE         NOT NULL,
  ClosesOn  DATE         NOT NULL,
  Mandatory BIT          NOT NULL,
  IsOpen    BIT          NOT NULL CONSTRAINT DF_CyclePhases_IsOpen DEFAULT (0),
  SortOrder INT          NOT NULL,
  CONSTRAINT PK_CyclePhases PRIMARY KEY (CycleId, Code),
  CONSTRAINT CK_CyclePhases_Dates CHECK (ClosesOn >= OpensOn)
);

-- القيم العددية القابلة للتهيئة لكل دورة.
CREATE TABLE dbo.CycleSettings (
  CycleId            INT  NOT NULL CONSTRAINT PK_CycleSettings PRIMARY KEY CONSTRAINT FK_CycleSettings_Cycles REFERENCES dbo.Cycles(Id),
  MinGoals           INT  NOT NULL, -- BR-PLN-01
  MaxGoals           INT  NOT NULL,
  MinGoalWeight      DECIMAL(9,4) NOT NULL, -- BR-PLN-02 (نسبة مئوية)
  MinQualGoals       INT  NOT NULL, -- BR-PLN-08
  MinGoalMonths      INT  NOT NULL, -- BR-PLN-04
  ConsentDays        INT  NOT NULL, -- BR-PLN-14: أيام عمل لموافقة الموظف قبل الاعتماد باعتماد المدير
  ConsentReminderDay INT  NOT NULL,
  ActionReminderDays INT  NOT NULL, -- NT-02: تذكير بعد أيام عمل بلا إجراء
  NewHirePlanDays    INT  NOT NULL, -- SC-01
  DirectChangeUntil  DATE NOT NULL, -- BR-CHG-01: آخر يوم للتعديل المباشر
  GoalTextMax        INT  NOT NULL, -- BR-PLN-03
  DevGoalMax         INT  NOT NULL, -- BR-PLN-12
  DevMethodsMax      INT  NOT NULL
);

-- المستويات الوظيفية في الدورة: exec | manager | supervisor | pro | support_goals | support_std
CREATE TABLE dbo.JobLevels (
  CycleId      INT           NOT NULL CONSTRAINT FK_JobLevels_Cycles REFERENCES dbo.Cycles(Id),
  Code         VARCHAR(20)   NOT NULL,
  Name         NVARCHAR(100) NOT NULL,
  HasGoals     BIT           NOT NULL, -- قسم الأهداف ظاهر
  HasStandards BIT           NOT NULL, -- معايير الأداء الأربعة بدل الأهداف (BR-PLN-10)
  IsLeader     BIT           NOT NULL, -- الأهداف النوعية (BR-PLN-06)
  SortOrder    INT           NOT NULL,
  CONSTRAINT PK_JobLevels PRIMARY KEY (CycleId, Code)
);

-- عناصر القياس وأوزانها لكل مستوى (مجموعها 100 — BR-CFG-01/02). Code: goals | standards | competencies | أي عنصر إضافي
CREATE TABLE dbo.LevelElements (
  CycleId   INT           NOT NULL,
  LevelCode VARCHAR(20)   NOT NULL,
  Code      VARCHAR(30)   NOT NULL,
  Name      NVARCHAR(100) NOT NULL,
  Weight    DECIMAL(9,4)  NOT NULL, -- نسبة مئوية
  MaxScore  DECIMAL(9,4)  NOT NULL CONSTRAINT DF_LevelElements_Max DEFAULT (5),
  Source    VARCHAR(20)   NOT NULL CONSTRAINT DF_LevelElements_Source DEFAULT ('form'), -- form | manual | import
  SortOrder INT           NOT NULL,
  CONSTRAINT PK_LevelElements PRIMARY KEY (CycleId, LevelCode, Code),
  CONSTRAINT FK_LevelElements_Levels FOREIGN KEY (CycleId, LevelCode) REFERENCES dbo.JobLevels(CycleId, Code),
  CONSTRAINT CK_LevelElements_Weight CHECK (Weight > 0 AND Weight <= 100)
);

-- ملفات المسميات: يُسند المستوى والجدارات بأطول بادئة مطابقة لمسمى الموظف (BR-CFG-03، BR-CFG-07).
CREATE TABLE dbo.TitleProfiles (
  Id        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TitleProfiles PRIMARY KEY,
  CycleId   INT           NOT NULL CONSTRAINT FK_TitleProfiles_Cycles REFERENCES dbo.Cycles(Id),
  Pattern   NVARCHAR(200) NOT NULL, -- بادئة المسمى
  Label     NVARCHAR(300) NOT NULL, -- وصف الفئة كما في المصفوفة
  LevelCode VARCHAR(20)   NOT NULL,
  IsActive  BIT           NOT NULL CONSTRAINT DF_TitleProfiles_IsActive DEFAULT (1), -- المسميات «غير المفعّلة»
  Note      NVARCHAR(400) NOT NULL CONSTRAINT DF_TitleProfiles_Note DEFAULT (N''),
  CONSTRAINT UQ_TitleProfiles UNIQUE (CycleId, Pattern),
  CONSTRAINT FK_TitleProfiles_Levels FOREIGN KEY (CycleId, LevelCode) REFERENCES dbo.JobLevels(CycleId, Code)
);

CREATE TABLE dbo.TitleCompetencies (
  TitleProfileId INT     NOT NULL CONSTRAINT FK_TitleCompetencies_Profiles REFERENCES dbo.TitleProfiles(Id),
  CompetencyId   INT     NOT NULL CONSTRAINT FK_TitleCompetencies_Competencies REFERENCES dbo.Competencies(Id),
  Mastery        TINYINT NOT NULL,
  CONSTRAINT PK_TitleCompetencies PRIMARY KEY (TitleProfileId, CompetencyId),
  CONSTRAINT CK_TitleCompetencies_Mastery CHECK (Mastery BETWEEN 1 AND 4)
);

-- بنك الأهداف النوعية (BR-PLN-07): يُختار منه فقط. وصف المستويات خاص بالهدف إن وُجد، وإلا المقياس الوصفي العام.
CREATE TABLE dbo.QualGoals (
  Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_QualGoals PRIMARY KEY,
  CycleId     INT            NOT NULL CONSTRAINT FK_QualGoals_Cycles REFERENCES dbo.Cycles(Id),
  Axis        NVARCHAR(100)  NOT NULL,
  Title       NVARCHAR(200)  NOT NULL,
  Description NVARCHAR(1000) NOT NULL CONSTRAINT DF_QualGoals_Description DEFAULT (N''),
  IsInterim   BIT            NOT NULL CONSTRAINT DF_QualGoals_Interim DEFAULT (0), -- مؤقت حتى يصل البنك المعتمد
  IsActive    BIT            NOT NULL CONSTRAINT DF_QualGoals_IsActive DEFAULT (1),
  SortOrder   INT            NOT NULL,
  CONSTRAINT UQ_QualGoals UNIQUE (CycleId, Title)
);

CREATE TABLE dbo.QualGoalLevels (
  QualGoalId INT           NOT NULL CONSTRAINT FK_QualGoalLevels_Goals REFERENCES dbo.QualGoals(Id),
  [Level]    TINYINT       NOT NULL,
  [Text]     NVARCHAR(600) NOT NULL,
  CONSTRAINT PK_QualGoalLevels PRIMARY KEY (QualGoalId, [Level])
);

-- بنك الأهداف الفردية المقترحة، يُحدَّث سنوياً (اختياري الاستخدام).
CREATE TABLE dbo.GoalBank (
  Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_GoalBank PRIMARY KEY,
  CycleId      INT            NOT NULL CONSTRAINT FK_GoalBank_Cycles REFERENCES dbo.Cycles(Id),
  ExecDeptId   INT            NULL CONSTRAINT FK_GoalBank_ExecDepts REFERENCES dbo.ExecDepts(Id),
  DepartmentId INT            NULL CONSTRAINT FK_GoalBank_Departments REFERENCES dbo.Departments(Id),
  JobTitle     NVARCHAR(200)  NOT NULL CONSTRAINT DF_GoalBank_Title DEFAULT (N''),
  [Text]       NVARCHAR(200)  NOT NULL,
  Indicator    NVARCHAR(300)  NOT NULL CONSTRAINT DF_GoalBank_Indicator DEFAULT (N''),
  TargetType   VARCHAR(20)    NOT NULL CONSTRAINT DF_GoalBank_TargetType DEFAULT ('pct'),
  Direction    VARCHAR(10)    NOT NULL CONSTRAINT DF_GoalBank_Direction DEFAULT ('up'),
  Formula      NVARCHAR(500)  NOT NULL CONSTRAINT DF_GoalBank_Formula DEFAULT (N''),
  DataSource   NVARCHAR(300)  NOT NULL CONSTRAINT DF_GoalBank_Source DEFAULT (N''),
  IsActive     BIT            NOT NULL CONSTRAINT DF_GoalBank_IsActive DEFAULT (1)
);

-- المؤشرات التشغيلية والاستراتيجية المسقطة على الإدارات (US-03).
CREATE TABLE dbo.DeptKpis (
  Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DeptKpis PRIMARY KEY,
  CycleId      INT            NOT NULL CONSTRAINT FK_DeptKpis_Cycles REFERENCES dbo.Cycles(Id),
  ExecDeptId   INT            NOT NULL CONSTRAINT FK_DeptKpis_ExecDepts REFERENCES dbo.ExecDepts(Id),
  DepartmentId INT            NULL CONSTRAINT FK_DeptKpis_Departments REFERENCES dbo.Departments(Id),
  Code         NVARCHAR(40)   NOT NULL CONSTRAINT DF_DeptKpis_Code DEFAULT (N''),
  Name         NVARCHAR(400)  NOT NULL,
  Kind         VARCHAR(20)    NOT NULL CONSTRAINT DF_DeptKpis_Kind DEFAULT ('operational'), -- operational | strategic
  Unit         NVARCHAR(40)   NOT NULL CONSTRAINT DF_DeptKpis_Unit DEFAULT (N''),
  Target       DECIMAL(18,4)  NULL,
  Direction    VARCHAR(10)    NOT NULL CONSTRAINT DF_DeptKpis_Direction DEFAULT ('up'),
  Source       VARCHAR(20)    NOT NULL CONSTRAINT DF_DeptKpis_Source DEFAULT ('excel'), -- excel | qpr | manual
  IsActive     BIT            NOT NULL CONSTRAINT DF_DeptKpis_IsActive DEFAULT (1)
);

------------------------------------------------------------------
-- 4. سجل أداء الموظف في الدورة
------------------------------------------------------------------
-- المشمول في الدورة ولقطة تصنيفه عند الإطلاق (US-02). التعديل اليدوي يتطلب سبباً.
CREATE TABLE dbo.CycleEmployees (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CycleEmployees PRIMARY KEY,
  CycleId         INT           NOT NULL CONSTRAINT FK_CycleEmployees_Cycles REFERENCES dbo.Cycles(Id),
  EmployeeId      INT           NOT NULL CONSTRAINT FK_CycleEmployees_Employees REFERENCES dbo.Employees(Id),
  LevelCode       VARCHAR(20)   NULL,
  TitleProfileId  INT           NULL CONSTRAINT FK_CycleEmployees_Profiles REFERENCES dbo.TitleProfiles(Id),
  ManagerId       INT           NULL CONSTRAINT FK_CycleEmployees_Manager REFERENCES dbo.Employees(Id),
  IsIncluded      BIT           NOT NULL CONSTRAINT DF_CycleEmployees_Included DEFAULT (1),
  ForcedExcluded  BIT           NOT NULL CONSTRAINT DF_CycleEmployees_Forced DEFAULT (0), -- مستثنى من التصنيف الإجباري (BR-LCH-02)
  RewardEligible  VARCHAR(10)   NOT NULL CONSTRAINT DF_CycleEmployees_Reward DEFAULT ('yes'), -- yes | no | prorata
  SpecialCase     VARCHAR(10)   NULL, -- SC-01 .. SC-14
  InternalOnly    BIT           NOT NULL CONSTRAINT DF_CycleEmployees_Internal DEFAULT (0), -- SC-03: تقييم داخلي لا يُرفع
  MaxGoals        INT           NULL, -- تجاوز الحد الأعلى للأهداف (SC-02: 3)
  NoMinGoals      BIT           NOT NULL CONSTRAINT DF_CycleEmployees_NoMin DEFAULT (0),
  PlanDueDate     DATE          NULL,
  OverrideReason  NVARCHAR(400) NOT NULL CONSTRAINT DF_CycleEmployees_Reason DEFAULT (N''),
  [State]         VARCHAR(30)   NOT NULL CONSTRAINT DF_CycleEmployees_State DEFAULT ('not_started'), -- حالة سجل التخطيط
  StateAt         DATETIME2(0)  NOT NULL CONSTRAINT DF_CycleEmployees_StateAt DEFAULT (SYSUTCDATETIME()),
  ManagerApprovedAt DATETIME2(0) NULL,
  ApprovedAt      DATETIME2(0)  NULL,
  AutoApproved    BIT           NOT NULL CONSTRAINT DF_CycleEmployees_Auto DEFAULT (0),
  PlanVersion     INT           NOT NULL CONSTRAINT DF_CycleEmployees_Version DEFAULT (0),
  RowVer          ROWVERSION,
  CONSTRAINT UQ_CycleEmployees UNIQUE (CycleId, EmployeeId)
);
CREATE INDEX IX_CycleEmployees_Manager ON dbo.CycleEmployees (CycleId, ManagerId);

-- الأهداف الذكية والنوعية للمسودة والإصدار الحالي (BR-PLN-01 إلى BR-PLN-09).
CREATE TABLE dbo.Goals (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Goals PRIMARY KEY,
  CycleEmployeeId INT            NOT NULL CONSTRAINT FK_Goals_CycleEmployees REFERENCES dbo.CycleEmployees(Id),
  Kind            VARCHAR(10)    NOT NULL, -- smart | qual
  SortOrder       INT            NOT NULL,
  [Text]          NVARCHAR(200)  NOT NULL CONSTRAINT DF_Goals_Text DEFAULT (N''),
  KpiId           INT            NULL CONSTRAINT FK_Goals_Kpis REFERENCES dbo.DeptKpis(Id),
  QualGoalId      INT            NULL CONSTRAINT FK_Goals_Qual REFERENCES dbo.QualGoals(Id),
  TargetType      VARCHAR(20)    NULL, -- pct | count | amount | time | binary
  TargetValue     DECIMAL(18,4)  NULL,
  Direction       VARCHAR(10)    NULL, -- up | down | change
  Formula         NVARCHAR(500)  NOT NULL CONSTRAINT DF_Goals_Formula DEFAULT (N''),
  DataSource      NVARCHAR(300)  NOT NULL CONSTRAINT DF_Goals_Source DEFAULT (N''),
  StartDate       DATE           NULL,
  EndDate         DATE           NULL,
  Weight          DECIMAL(9,4)   NOT NULL CONSTRAINT DF_Goals_Weight DEFAULT (0),
  Details         NVARCHAR(1000) NOT NULL CONSTRAINT DF_Goals_Details DEFAULT (N''),
  CONSTRAINT CK_Goals_Kind CHECK (Kind IN ('smart','qual'))
);
CREATE INDEX IX_Goals_Record ON dbo.Goals (CycleEmployeeId);

-- جدول الهدف الثنائي أو ذي المستهدف الصفري: النتيجة ← المستوى (BR-CAL-03).
CREATE TABLE dbo.GoalOutcomeMap (
  GoalId    INT           NOT NULL CONSTRAINT FK_GoalOutcomeMap_Goals REFERENCES dbo.Goals(Id) ON DELETE CASCADE,
  SortOrder INT           NOT NULL,
  Outcome   NVARCHAR(200) NOT NULL,
  [Level]   TINYINT       NOT NULL,
  CONSTRAINT PK_GoalOutcomeMap PRIMARY KEY (GoalId, SortOrder),
  CONSTRAINT CK_GoalOutcomeMap_Level CHECK ([Level] BETWEEN 1 AND 5)
);

-- الجدارات المسندة للموظف ومستواها المستهدف، لقطة من ملف المسمى عند الإطلاق (BR-CFG-07).
CREATE TABLE dbo.RecordCompetencies (
  CycleEmployeeId INT     NOT NULL CONSTRAINT FK_RecordCompetencies_Records REFERENCES dbo.CycleEmployees(Id),
  CompetencyId    INT     NOT NULL CONSTRAINT FK_RecordCompetencies_Competencies REFERENCES dbo.Competencies(Id),
  Mastery         TINYINT NOT NULL,
  CONSTRAINT PK_RecordCompetencies PRIMARY KEY (CycleEmployeeId, CompetencyId)
);

-- خطة التطوير الفردية (BR-PLN-12).
CREATE TABLE dbo.DevPlanItems (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DevPlanItems PRIMARY KEY,
  CycleEmployeeId INT           NOT NULL CONSTRAINT FK_DevPlanItems_Records REFERENCES dbo.CycleEmployees(Id),
  SortOrder       INT           NOT NULL,
  CompetencyId    INT           NULL CONSTRAINT FK_DevPlanItems_Competencies REFERENCES dbo.Competencies(Id),
  ElementId       INT           NULL CONSTRAINT FK_DevPlanItems_Elements REFERENCES dbo.CompetencyElements(Id),
  CurrentMastery  TINYINT       NULL,
  TargetMastery   TINYINT       NULL,
  Priority        VARCHAR(30)   NULL,
  DevGoal         NVARCHAR(100) NOT NULL CONSTRAINT DF_DevPlanItems_Goal DEFAULT (N''),
  Methods         VARCHAR(200)  NOT NULL CONSTRAINT DF_DevPlanItems_Methods DEFAULT (''), -- رموز مفصولة بفاصلة
  Activity        NVARCHAR(500) NOT NULL CONSTRAINT DF_DevPlanItems_Activity DEFAULT (N''),
  Measure         NVARCHAR(300) NOT NULL CONSTRAINT DF_DevPlanItems_Measure DEFAULT (N''),
  TargetQuarter   TINYINT       NULL,
  Resources       NVARCHAR(300) NOT NULL CONSTRAINT DF_DevPlanItems_Resources DEFAULT (N''),
  [Status]        VARCHAR(30)   NULL
);

-- إصدارات الأهداف المعتمدة (BR-CHG-04): لقطة كاملة عند كل اعتماد.
CREATE TABLE dbo.PlanVersions (
  Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PlanVersions PRIMARY KEY,
  CycleEmployeeId INT            NOT NULL CONSTRAINT FK_PlanVersions_Records REFERENCES dbo.CycleEmployees(Id),
  VersionNo       INT            NOT NULL,
  Snapshot        NVARCHAR(MAX)  NOT NULL,
  Reason          NVARCHAR(1000) NOT NULL,
  ApprovedBy      INT            NULL CONSTRAINT FK_PlanVersions_Users REFERENCES dbo.Users(Id),
  CreatedAt       DATETIME2(0)   NOT NULL CONSTRAINT DF_PlanVersions_CreatedAt DEFAULT (SYSUTCDATETIME()),
  CONSTRAINT UQ_PlanVersions UNIQUE (CycleEmployeeId, VersionNo)
);

-- ملاحظات على السجل: ملاحظات مدير المدير، أسباب الإعادة، ملاحظات عامة.
CREATE TABLE dbo.RecordComments (
  Id               INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_RecordComments PRIMARY KEY,
  CycleEmployeeId  INT            NOT NULL CONSTRAINT FK_RecordComments_Records REFERENCES dbo.CycleEmployees(Id),
  Kind             VARCHAR(20)    NOT NULL, -- next_level | return | note
  AuthorUserId     INT            NOT NULL CONSTRAINT FK_RecordComments_Users REFERENCES dbo.Users(Id),
  AuthorEmployeeId INT            NULL CONSTRAINT FK_RecordComments_Employees REFERENCES dbo.Employees(Id),
  [Text]           NVARCHAR(2000) NOT NULL,
  CreatedAt        DATETIME2(0)   NOT NULL CONSTRAINT DF_RecordComments_CreatedAt DEFAULT (SYSUTCDATETIME()),
  SeenAt           DATETIME2(0)   NULL
);

------------------------------------------------------------------
-- 5. سير العمل والإشعارات والتدقيق
------------------------------------------------------------------
-- الانتقالات المسموحة تُعرَّف بيانات، فيُضاف مسار كل مرحلة دون إعادة بناء المحرك.
-- Actor: employee | manager | next_level | specialist | system
CREATE TABLE dbo.WfTransitions (
  Stage          VARCHAR(20)   NOT NULL,
  Action         VARCHAR(30)   NOT NULL,
  FromState      VARCHAR(30)   NOT NULL,
  ToState        VARCHAR(30)   NOT NULL,
  Actor          VARCHAR(20)   NOT NULL,
  RequiresReason BIT           NOT NULL,
  Name           NVARCHAR(100) NOT NULL,
  CONSTRAINT PK_WfTransitions PRIMARY KEY (Stage, Action, FromState)
);

CREATE TABLE dbo.WfStates (
  Stage     VARCHAR(20)   NOT NULL,
  Code      VARCHAR(30)   NOT NULL,
  Name      NVARCHAR(100) NOT NULL,
  Owner     VARCHAR(20)   NULL, -- من ينتظر منه الإجراء
  SortOrder INT           NOT NULL,
  CONSTRAINT PK_WfStates PRIMARY KEY (Stage, Code)
);

-- كل انتقال يُسجَّل (BR-WF-01)، مع النائب عنه إن كان بتفويض (BR-ROL-05).
CREATE TABLE dbo.WfLog (
  Id                  BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_WfLog PRIMARY KEY,
  CycleEmployeeId     INT            NOT NULL CONSTRAINT FK_WfLog_Records REFERENCES dbo.CycleEmployees(Id),
  Stage               VARCHAR(20)    NOT NULL,
  Action              VARCHAR(30)    NOT NULL,
  FromState           VARCHAR(30)    NOT NULL,
  ToState             VARCHAR(30)    NOT NULL,
  ActorUserId         INT            NULL CONSTRAINT FK_WfLog_Users REFERENCES dbo.Users(Id), -- NULL = النظام
  OnBehalfOfEmployeeId INT           NULL CONSTRAINT FK_WfLog_Behalf REFERENCES dbo.Employees(Id),
  Note                NVARCHAR(2000) NOT NULL CONSTRAINT DF_WfLog_Note DEFAULT (N''),
  At                  DATETIME2(0)   NOT NULL CONSTRAINT DF_WfLog_At DEFAULT (SYSUTCDATETIME())
);
CREATE INDEX IX_WfLog_Record ON dbo.WfLog (CycleEmployeeId, Id);

CREATE TABLE dbo.NotificationTemplates (
  Code    VARCHAR(20)    NOT NULL CONSTRAINT PK_NotificationTemplates PRIMARY KEY, -- NT-01 ..
  Title   NVARCHAR(200)  NOT NULL,
  Body    NVARCHAR(2000) NOT NULL,
  IsEmail BIT            NOT NULL CONSTRAINT DF_NotificationTemplates_Email DEFAULT (1)
);

CREATE TABLE dbo.Notifications (
  Id              BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Notifications PRIMARY KEY,
  EmployeeId      INT            NOT NULL CONSTRAINT FK_Notifications_Employees REFERENCES dbo.Employees(Id),
  Code            VARCHAR(20)    NOT NULL,
  Title           NVARCHAR(200)  NOT NULL,
  Body            NVARCHAR(2000) NOT NULL,
  CycleEmployeeId INT            NULL CONSTRAINT FK_Notifications_Records REFERENCES dbo.CycleEmployees(Id),
  DedupKey        NVARCHAR(200)  NULL, -- يمنع تكرار التذكير نفسه
  CreatedAt       DATETIME2(0)   NOT NULL CONSTRAINT DF_Notifications_CreatedAt DEFAULT (SYSUTCDATETIME()),
  ReadAt          DATETIME2(0)   NULL,
  EmailedAt       DATETIME2(0)   NULL
);
CREATE INDEX IX_Notifications_Employee ON dbo.Notifications (EmployeeId, Id DESC);
CREATE UNIQUE INDEX UX_Notifications_Dedup ON dbo.Notifications (DedupKey) WHERE DedupKey IS NOT NULL;

-- سجل غير قابل للتعديل لكل إجراء (NFR-06): القيمة قبل وبعد والسبب.
CREATE TABLE dbo.AuditLog (
  Id         BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AuditLog PRIMARY KEY,
  At         DATETIME2(0)   NOT NULL CONSTRAINT DF_AuditLog_At DEFAULT (SYSUTCDATETIME()),
  UserId     INT            NULL CONSTRAINT FK_AuditLog_Users REFERENCES dbo.Users(Id),
  UserName   NVARCHAR(200)  NOT NULL,
  Action     NVARCHAR(200)  NOT NULL,
  Entity     VARCHAR(40)    NOT NULL,
  EntityId   NVARCHAR(60)   NOT NULL CONSTRAINT DF_AuditLog_EntityId DEFAULT (N''),
  Target     NVARCHAR(400)  NOT NULL CONSTRAINT DF_AuditLog_Target DEFAULT (N''),
  [Before]   NVARCHAR(MAX)  NULL,
  [After]    NVARCHAR(MAX)  NULL,
  Reason     NVARCHAR(1000) NOT NULL CONSTRAINT DF_AuditLog_Reason DEFAULT (N''),
  ExecDeptId INT            NULL
);
CREATE INDEX IX_AuditLog_Entity ON dbo.AuditLog (Entity, EntityId);

-- منع تعديل سجل التدقيق أو حذفه من قاعدة البيانات نفسها.
EXEC('CREATE TRIGGER dbo.TR_AuditLog_ReadOnly ON dbo.AuditLog INSTEAD OF UPDATE, DELETE AS BEGIN RAISERROR(N''سجل التدقيق غير قابل للتعديل.'', 16, 1); ROLLBACK; END');

CREATE TABLE dbo.ImportBatches (
  Id        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ImportBatches PRIMARY KEY,
  Source    VARCHAR(20)    NOT NULL, -- hr_file | qpr
  FileName  NVARCHAR(260)  NOT NULL,
  Summary   NVARCHAR(2000) NOT NULL,
  AppliedBy INT            NOT NULL CONSTRAINT FK_ImportBatches_Users REFERENCES dbo.Users(Id),
  AppliedAt DATETIME2(0)   NOT NULL CONSTRAINT DF_ImportBatches_At DEFAULT (SYSUTCDATETIME())
);
