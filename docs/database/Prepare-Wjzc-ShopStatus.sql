SET XACT_ABORT ON;
IF DB_NAME() <> N'wjzc' THROW 51320, 'This migration is restricted to the wjzc platform database.', 1;
BEGIN TRANSACTION;
IF COL_LENGTH(N'dbo.Shop',N'IsDisabled') IS NULL
    ALTER TABLE dbo.Shop ADD IsDisabled bit NOT NULL CONSTRAINT DF_Shop_IsDisabled DEFAULT(0);
IF COL_LENGTH(N'dbo.Shop',N'DisabledReason') IS NULL
    ALTER TABLE dbo.Shop ADD DisabledReason nvarchar(2000) NULL;
IF COL_LENGTH(N'dbo.Shop',N'StatusRevision') IS NULL
    ALTER TABLE dbo.Shop ADD StatusRevision bigint NOT NULL CONSTRAINT DF_Shop_StatusRevision DEFAULT(0);
IF COL_LENGTH(N'dbo.Shop',N'StatusChangedOnUtc') IS NULL
    ALTER TABLE dbo.Shop ADD StatusChangedOnUtc datetime2 NULL;
IF COL_LENGTH(N'dbo.Shop',N'StatusChangedBy') IS NULL
    ALTER TABLE dbo.Shop ADD StatusChangedBy uniqueidentifier NULL;
COMMIT;
