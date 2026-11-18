SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
IF DB_NAME() <> N'wjzc'
    THROW 51310, 'This migration is restricted to the wjzc platform database.', 1;

BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.ShopApplication', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ShopApplication
    (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_ShopApplication PRIMARY KEY,
        ApplicantSubject nvarchar(200) NOT NULL,
        Name nvarchar(400) NOT NULL,
        ContactName nvarchar(200) NOT NULL,
        Phone nvarchar(50) NOT NULL,
        Description nvarchar(4000) NOT NULL,
        Status tinyint NOT NULL CONSTRAINT DF_ShopApplication_Status DEFAULT 0,
        ReviewNote nvarchar(2000) NULL,
        ReviewerGlobalPersonId uniqueidentifier NULL,
        OwnerGlobalPersonId uniqueidentifier NULL,
        ShopId int NULL,
        CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_ShopApplication_Created DEFAULT SYSUTCDATETIME(),
        ReviewedOnUtc datetime2(3) NULL,
        CONSTRAINT CK_ShopApplication_Status CHECK (Status IN (0,1,2,3)),
        CONSTRAINT CK_ShopApplication_ApprovedShop CHECK
            ((Status IN (0,3) AND ShopId IS NULL) OR (Status IN (1,2) AND ShopId IS NOT NULL AND OwnerGlobalPersonId IS NOT NULL)),
        CONSTRAINT FK_ShopApplication_Shop FOREIGN KEY (ShopId) REFERENCES dbo.Shop(Id)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ShopApplication') AND name=N'IX_ShopApplication_Applicant')
    CREATE INDEX IX_ShopApplication_Applicant ON dbo.ShopApplication(ApplicantSubject, CreatedOnUtc);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ShopApplication') AND name=N'UX_ShopApplication_Shop')
    CREATE UNIQUE INDEX UX_ShopApplication_Shop ON dbo.ShopApplication(ShopId) WHERE ShopId IS NOT NULL;
IF COL_LENGTH('dbo.ShopApplication','CategoryId') IS NULL
    ALTER TABLE dbo.ShopApplication ADD CategoryId int NULL, Location nvarchar(500) NOT NULL CONSTRAINT DF_ShopApplication_Location DEFAULT N'',
        Latitude float NULL, Longitude float NULL, HostingMode nvarchar(20) NOT NULL CONSTRAINT DF_ShopApplication_Hosting DEFAULT N'platform', AgreementVersion nvarchar(100) NULL;
IF COL_LENGTH('dbo.ShopApplication','ExternalUrl') IS NULL
    ALTER TABLE dbo.ShopApplication ADD ExternalUrl nvarchar(400) NULL;
IF OBJECT_ID(N'dbo.ShopAgreementDocument',N'U') IS NULL
    CREATE TABLE dbo.ShopAgreementDocument(Id uniqueidentifier NOT NULL PRIMARY KEY, FileName nvarchar(200) NOT NULL,
        Content varbinary(max) NOT NULL, CreatedOnUtc datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME());
IF COL_LENGTH('dbo.ShopAgreementDocument','Revision') IS NULL
    ALTER TABLE dbo.ShopAgreementDocument ADD Revision bigint IDENTITY(1,1) NOT NULL;
IF OBJECT_ID(N'dbo.ShopApplicationImage',N'U') IS NULL
    CREATE TABLE dbo.ShopApplicationImage(
        ApplicationId uniqueidentifier NOT NULL REFERENCES dbo.ShopApplication(Id),
        Kind nvarchar(20) NOT NULL CHECK(Kind IN (N'logo',N'license',N'storefront')),
        FileName nvarchar(200) NOT NULL, Content varbinary(max) NOT NULL, ContentHash binary(32) NOT NULL,
        PRIMARY KEY(ApplicationId,Kind));
IF OBJECT_ID(N'dbo.ShopApplicationAgreementSigning',N'U') IS NULL
    CREATE TABLE dbo.ShopApplicationAgreementSigning(
        ApplicationId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.ShopApplication(Id),
        AgreementVersion nvarchar(100) NOT NULL, SignerSubject nvarchar(200) NOT NULL, SignerName nvarchar(200) NOT NULL,
        SignedOnUtc datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
        AgreementSnapshot varbinary(max) NOT NULL, AgreementFileName nvarchar(200) NOT NULL, AgreementContentType nvarchar(100) NOT NULL, AgreementHash binary(32) NOT NULL,
        SignaturePng varbinary(max) NULL, SignatureHash binary(32) NULL,
        SignedFile varbinary(max) NULL, SignedFileName nvarchar(200) NULL, SignedFileContentType nvarchar(100) NULL, SignedFileHash binary(32) NULL,
        CHECK(SignaturePng IS NOT NULL OR SignedFile IS NOT NULL));
IF OBJECT_ID(N'dbo.ShopApplicationDraft',N'U') IS NULL
    CREATE TABLE dbo.ShopApplicationDraft(ApplicantSubject nvarchar(200) NOT NULL PRIMARY KEY,
        RequestId uniqueidentifier NOT NULL, Payload nvarchar(max) NOT NULL CHECK(ISJSON(Payload)=1),
        Revision bigint NOT NULL, LastSaveId uniqueidentifier NOT NULL, PayloadHash binary(32) NOT NULL,
        UpdatedOnUtc datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME());
IF OBJECT_ID(N'dbo.ShopApplicationLocationChange',N'U') IS NULL
    CREATE TABLE dbo.ShopApplicationLocationChange(
        Id uniqueidentifier NOT NULL PRIMARY KEY,ApplicationId uniqueidentifier NOT NULL REFERENCES dbo.ShopApplication(Id),
        ReviewerSubject nvarchar(200) NOT NULL,ReviewerGlobalPersonId uniqueidentifier NOT NULL,RequestHash binary(32) NOT NULL,
        OldLocation nvarchar(500) NOT NULL,OldLatitude float NULL,OldLongitude float NULL,
        NewLocation nvarchar(500) NOT NULL,NewLatitude float NOT NULL,NewLongitude float NOT NULL,
        Reason nvarchar(2000) NOT NULL,CreatedOnUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
IF OBJECT_ID(N'dbo.ShopSelfHosting',N'U') IS NULL
    CREATE TABLE dbo.ShopSelfHosting(
        ShopId int NOT NULL PRIMARY KEY REFERENCES dbo.Shop(Id),Generation uniqueidentifier NOT NULL,
        KeyHash binary(32) NOT NULL,Stage nvarchar(30) NOT NULL,
        LastSeenUtc datetime2 NULL,Error nvarchar(500) NULL);
COMMIT TRANSACTION;
