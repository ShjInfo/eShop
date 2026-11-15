SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
IF DB_NAME() <> N'wjzc' THROW 51330,'This migration is restricted to the wjzc platform database.',1;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.PlatformPrivateMessage',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PlatformPrivateMessage(
        Id uniqueidentifier NOT NULL PRIMARY KEY,ThreadId uniqueidentifier NOT NULL,ReplyToMessageId uniqueidentifier NULL,
        ShopId int NULL,StatusRevision bigint NULL,ApplicationId uniqueidentifier NULL,
        FromSubject nvarchar(200) NULL,FromPersonGuid uniqueidentifier NULL,FromName nvarchar(256) NOT NULL,
        ToSubject nvarchar(200) NULL,ToPersonGuid uniqueidentifier NULL,
        Subject nvarchar(500) NOT NULL,[Text] nvarchar(4000) NOT NULL,
        IsRead bit NOT NULL DEFAULT(0),IsDeletedByAuthor bit NOT NULL DEFAULT(0),IsDeletedByRecipient bit NOT NULL DEFAULT(0),
        CreatedOnUtc datetime2 NOT NULL DEFAULT(SYSUTCDATETIME()),
        CHECK(ToSubject IS NOT NULL OR ToPersonGuid IS NOT NULL));
    CREATE UNIQUE INDEX UX_PlatformMessage_Status ON dbo.PlatformPrivateMessage(ShopId,StatusRevision) WHERE StatusRevision IS NOT NULL;
    CREATE INDEX IX_PlatformMessage_Recipient ON dbo.PlatformPrivateMessage(ToSubject,IsRead,CreatedOnUtc);
    CREATE INDEX IX_PlatformMessage_Person ON dbo.PlatformPrivateMessage(ToPersonGuid,IsRead);
    CREATE INDEX IX_PlatformMessage_Thread ON dbo.PlatformPrivateMessage(ThreadId,CreatedOnUtc);
END;
IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.PlatformPrivateMessage') AND name=N'ShopId' AND is_nullable=0)
    ALTER TABLE dbo.PlatformPrivateMessage ALTER COLUMN ShopId int NULL;
IF COL_LENGTH(N'dbo.PlatformPrivateMessage',N'ApplicationId') IS NULL
    EXEC(N'ALTER TABLE dbo.PlatformPrivateMessage ADD ApplicationId uniqueidentifier NULL;');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.PlatformPrivateMessage') AND name=N'IX_PlatformMessage_Application')
    EXEC(N'CREATE INDEX IX_PlatformMessage_Application ON dbo.PlatformPrivateMessage(ApplicationId,CreatedOnUtc);');
IF OBJECT_ID(N'dbo.ShopApplicationLocationChange',N'U') IS NOT NULL
    EXEC(N'UPDATE m SET ApplicationId=c.ApplicationId FROM dbo.PlatformPrivateMessage m JOIN dbo.ShopApplicationLocationChange c ON c.Id=m.Id WHERE m.ApplicationId IS NULL;');
EXEC(N'WHILE EXISTS(SELECT 1 FROM dbo.PlatformPrivateMessage m JOIN dbo.PlatformPrivateMessage p ON p.Id=m.ReplyToMessageId AND p.ThreadId=m.ThreadId WHERE m.ApplicationId IS NULL AND p.ApplicationId IS NOT NULL)
    UPDATE m SET ApplicationId=p.ApplicationId FROM dbo.PlatformPrivateMessage m JOIN dbo.PlatformPrivateMessage p ON p.Id=m.ReplyToMessageId AND p.ThreadId=m.ThreadId WHERE m.ApplicationId IS NULL AND p.ApplicationId IS NOT NULL;');
IF OBJECT_ID(N'dbo.PlatformMessageSettings',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PlatformMessageSettings(Id int NOT NULL PRIMARY KEY CHECK(Id=1),MaxAttachmentBytes bigint NOT NULL);
    INSERT dbo.PlatformMessageSettings VALUES(1,5242880);
END;
IF OBJECT_ID(N'dbo.PlatformMessageSendBatch',N'U') IS NULL
    CREATE TABLE dbo.PlatformMessageSendBatch(Id uniqueidentifier NOT NULL PRIMARY KEY,FromSubject nvarchar(200) NOT NULL,RequestHash binary(32) NOT NULL);
IF OBJECT_ID(N'dbo.PlatformMessageAttachment',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PlatformMessageAttachment(Id uniqueidentifier NOT NULL PRIMARY KEY,MessageId uniqueidentifier NOT NULL REFERENCES dbo.PlatformPrivateMessage(Id),
        FileName nvarchar(200) NOT NULL,Content varbinary(max) NOT NULL);
    CREATE INDEX IX_PlatformMessageAttachment_Message ON dbo.PlatformMessageAttachment(MessageId);
END;
IF OBJECT_ID(N'dbo.ShopApplicationReviewNotice',N'U') IS NULL
    CREATE TABLE dbo.ShopApplicationReviewNotice(ApplicationId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.ShopApplication(Id),
        MessageId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.PlatformPrivateMessage(Id),CreatedOnUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
COMMIT;
