-- المرحلة الرابعة: تقييم نهاية العام (PR-06) ومحرك الاحتساب (القسم 5).

-- موعد التقييم الذاتي: بعده لا يعطّل غيابه تقييم المدير (BR-YE-01)
ALTER TABLE dbo.CycleSettings ADD SelfAssessmentUntil DATE NULL;
-- أيام الإجازة المرضية في الدورة (SC-05، SC-06) يدخلها مختص إدارة الأداء إلى أن يُربط نظام الإجازات
ALTER TABLE dbo.CycleEmployees ADD SickLeaveDays INT NULL;
GO
UPDATE s SET SelfAssessmentUntil = DATEADD(DAY, 9, p.OpensOn)
 FROM dbo.CycleSettings s JOIN dbo.CyclePhases p ON p.CycleId = s.CycleId AND p.Code = 'yearend';
GO

CREATE TABLE dbo.YearendReviews (
  Id                INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_YearendReviews PRIMARY KEY,
  CycleEmployeeId   INT            NOT NULL CONSTRAINT FK_Yearend_Records REFERENCES dbo.CycleEmployees(Id),
  [State]           VARCHAR(30)    NOT NULL, -- not_started | manager_draft | awaiting_next_level | returned | approved
  SelfState         VARCHAR(20)    NOT NULL CONSTRAINT DF_Yearend_SelfState DEFAULT ('none'), -- none | draft | submitted
  SelfSummary       NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_Yearend_SelfSummary DEFAULT (N''),
  SelfSubmittedAt   DATETIME2(0)   NULL,
  PlanVersion       INT            NOT NULL,
  DevAssessment     NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_Yearend_Dev DEFAULT (N''),
  NextSteps         NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_Yearend_Next DEFAULT (N''),
  RecommendedAction VARCHAR(30)    NULL, -- من القائمة action
  Score             DECIMAL(28,18) NULL, -- F الدقيقة دون تقريب (BR-CAL-09)
  CalcRating        INT            NULL, -- التقييم المحسوب قبل القيد
  Rating            INT            NULL, -- بعد القيد (BR-CAL-11)
  CapReason         NVARCHAR(400)  NOT NULL CONSTRAINT DF_Yearend_Cap DEFAULT (N''),
  SubmittedBy       INT            NULL CONSTRAINT FK_Yearend_SubmittedBy REFERENCES dbo.Users(Id),
  SubmittedAt       DATETIME2(0)   NULL,
  OnBehalfOfEmployeeId INT         NULL CONSTRAINT FK_Yearend_Behalf REFERENCES dbo.Employees(Id),
  ApprovedBy        INT            NULL CONSTRAINT FK_Yearend_ApprovedBy REFERENCES dbo.Users(Id),
  ApprovedAt        DATETIME2(0)   NULL,
  CreatedAt         DATETIME2(0)   NOT NULL,
  UpdatedAt         DATETIME2(0)   NOT NULL,
  CONSTRAINT UQ_YearendReviews UNIQUE (CycleEmployeeId)
);

-- بنود التقييم: الأهداف، أو معايير الأداء، وعناصر الجدارات، والعناصر الإضافية
CREATE TABLE dbo.YearendItems (
  Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_YearendItems PRIMARY KEY,
  ReviewId       INT            NOT NULL CONSTRAINT FK_YearendItems_Reviews REFERENCES dbo.YearendReviews(Id),
  ItemType       VARCHAR(20)    NOT NULL, -- goal | standard | element | extra
  ItemKey        INT            NOT NULL, -- ترتيب الهدف، رقم المعيار، رقم العنصر، ترتيب العنصر الإضافي
  SelfRating     INT            NULL,
  SelfNote       NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_YearendItems_SelfNote DEFAULT (N''),
  Actual         DECIMAL(28,10) NULL, -- المنجز الفعلي للهدف الذكي
  Outcome        NVARCHAR(400)  NULL, -- النتيجة المختارة من جدول الهدف الثنائي (BR-CAL-03)
  Evidence       NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_YearendItems_Evidence DEFAULT (N''), -- مرجع البيانات
  Achievement    DECIMAL(28,18) NULL,
  Rating         INT            NULL,
  Justification  NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_YearendItems_Just DEFAULT (N''),
  OriginalRating INT            NULL, -- قبل تعديل مدير المدير (BR-YE-06)
  AdjustedBy     INT            NULL CONSTRAINT FK_YearendItems_AdjustedBy REFERENCES dbo.Users(Id),
  AdjustReason   NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_YearendItems_Adjust DEFAULT (N''),
  CONSTRAINT UQ_YearendItems UNIQUE (ReviewId, ItemType, ItemKey)
);

-- مبرر كل جدارة (BR-YE-03: إلزامي إذا قُيّم أي من عناصرها 1 أو 3)
CREATE TABLE dbo.YearendCompetencyNotes (
  ReviewId      INT            NOT NULL CONSTRAINT FK_YearendComp_Reviews REFERENCES dbo.YearendReviews(Id),
  CompetencyId  INT            NOT NULL,
  Justification NVARCHAR(MAX)  NOT NULL,
  CONSTRAINT PK_YearendCompetencyNotes PRIMARY KEY (ReviewId, CompetencyId)
);

-- المرفقات: إنجازات التقييم الذاتي، وأدلة المنجز الفعلي (BR-YE-04)
CREATE TABLE dbo.YearendAttachments (
  Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_YearendAttachments PRIMARY KEY,
  ReviewId    INT            NOT NULL CONSTRAINT FK_YearendAttachments_Reviews REFERENCES dbo.YearendReviews(Id),
  Owner       VARCHAR(10)    NOT NULL, -- self | manager
  ItemType    VARCHAR(20)    NULL,
  ItemKey     INT            NULL,
  FileName    NVARCHAR(260)  NOT NULL,
  ContentType VARCHAR(100)   NOT NULL,
  SizeBytes   INT            NOT NULL,
  Content     VARBINARY(MAX) NOT NULL,
  UploadedBy  INT            NOT NULL CONSTRAINT FK_YearendAttachments_Users REFERENCES dbo.Users(Id),
  UploadedAt  DATETIME2(0)   NOT NULL
);

-- درجات العناصر الإضافية (مثل 360) تُستقبل قبل الرفع (BR-YE-08)
CREATE TABLE dbo.ExtraScores (
  CycleEmployeeId INT           NOT NULL CONSTRAINT FK_ExtraScores_Records REFERENCES dbo.CycleEmployees(Id),
  ElementCode     VARCHAR(30)   NOT NULL,
  Score           DECIMAL(18,6) NOT NULL,
  EnteredBy       INT           NOT NULL CONSTRAINT FK_ExtraScores_Users REFERENCES dbo.Users(Id),
  EnteredAt       DATETIME2(0)  NOT NULL,
  CONSTRAINT PK_ExtraScores PRIMARY KEY (CycleEmployeeId, ElementCode)
);

INSERT INTO dbo.WfStates (Stage, Code, Name, Owner, SortOrder) VALUES
 ('yearend', 'not_started', N'لم يبدأ', 'manager', 1),
 ('yearend', 'manager_draft', N'مسودة المدير', 'manager', 2),
 ('yearend', 'awaiting_next_level', N'بانتظار مدير المدير', 'next_level', 3),
 ('yearend', 'returned', N'مُعاد للمدير', 'manager', 4),
 ('yearend', 'approved', N'تقييم أولي معتمد', NULL, 5);
INSERT INTO dbo.WfTransitions (Stage, Action, FromState, ToState, Actor, RequiresReason, Name) VALUES
 ('yearend', 'save', 'not_started', 'manager_draft', 'manager', 0, N'حفظ مسودة التقييم'),
 ('yearend', 'save', 'manager_draft', 'manager_draft', 'manager', 0, N'حفظ مسودة التقييم'),
 ('yearend', 'save', 'returned', 'returned', 'manager', 0, N'حفظ مسودة التقييم'),
 ('yearend', 'submit', 'not_started', 'awaiting_next_level', 'manager', 0, N'رفع التقييم لمدير المدير'),
 ('yearend', 'submit', 'manager_draft', 'awaiting_next_level', 'manager', 0, N'رفع التقييم لمدير المدير'),
 ('yearend', 'submit', 'returned', 'awaiting_next_level', 'manager', 0, N'رفع التقييم لمدير المدير'),
 ('yearend', 'adjust', 'awaiting_next_level', 'awaiting_next_level', 'next_level', 1, N'تعديل مدير المدير على بند'),
 ('yearend', 'return', 'awaiting_next_level', 'returned', 'next_level', 1, N'إعادة التقييم للمدير'),
 ('yearend', 'approve', 'awaiting_next_level', 'approved', 'next_level', 0, N'اعتماد التقييم الأولي'),
 ('yearend', 'reopen', 'approved', 'awaiting_next_level', 'specialist', 1, N'إعادة فتح التقييم');

INSERT INTO dbo.NotificationTemplates (Code, Title, Body) VALUES
 ('NT-01Y', N'بدء تقييم نهاية العام', N'بدأ تقييم نهاية العام لدورة {cycle}. التقييم الذاتي اختياري حتى {due}، ثم يقيّم المدير المباشر.'),
 ('NT-08', N'تقييم بانتظار اعتمادك', N'رفع {author} تقييم {employee} لاعتمادك.'),
 ('NT-08R', N'أُعيد التقييم إليك', N'أعاد {author} تقييم {employee}. السبب: {note}'),
 ('NT-08A', N'عدّل مدير المدير بنداً في التقييم', N'عدّل {author} بنداً في تقييم {employee}. السبب: {note}'),
 ('NT-08X', N'تقييم بانتظار إجراء', N'تقييم {employee} {state} منذ {days} أيام عمل.'),
 ('NT-08P', N'اعتُمد التقييم الأولي', N'اعتمد {author} التقييم الأولي لـ {employee}، ويمضي إلى المعايرة.'),
 ('NT-SELF', N'قدّم الموظف تقييمه الذاتي', N'قدّم {employee} تقييمه الذاتي لدورة {cycle}.');
