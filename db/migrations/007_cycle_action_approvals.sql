-- قرار 4 ديسمبر 2026: إطلاق الدورة وفتح مراحلها بطلب من مختص إدارة الأداء يعتمده المدير التنفيذي للموارد البشرية
CREATE TABLE dbo.CycleActionRequests (
  Id           INT IDENTITY(1,1) CONSTRAINT PK_CycleActionRequests PRIMARY KEY,
  CycleId      INT            NOT NULL CONSTRAINT FK_CycleActionRequests_Cycles REFERENCES dbo.Cycles(Id),
  [Action]     VARCHAR(10)    NOT NULL CONSTRAINT CK_CycleActionRequests_Action CHECK ([Action] IN ('launch', 'open')),
  PhaseCode    VARCHAR(20)    NULL,
  [State]      VARCHAR(10)    NOT NULL CONSTRAINT CK_CycleActionRequests_State CHECK ([State] IN ('pending', 'approved', 'rejected', 'cancelled')),
  Reason       NVARCHAR(MAX)  NOT NULL,
  RequestedBy  INT            NOT NULL CONSTRAINT FK_CycleActionRequests_Req REFERENCES dbo.Users(Id),
  RequestedAt  DATETIME2(0)   NOT NULL,
  DecidedBy    INT            NULL CONSTRAINT FK_CycleActionRequests_Dec REFERENCES dbo.Users(Id),
  DecidedAt    DATETIME2(0)   NULL,
  DecisionNote NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_CycleActionRequests_Note DEFAULT N''
);
INSERT INTO dbo.NotificationTemplates (Code, Title, Body) VALUES
 ('NT-CYR', N'طلب بانتظار اعتمادك', N'رفع {author} طلب {action}. {note}'),
 ('NT-CYD', N'قرار طلب الدورة', N'{decision} طلب {action}. {note}');
