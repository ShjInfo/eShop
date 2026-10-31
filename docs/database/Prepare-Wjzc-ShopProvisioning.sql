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
    THROW 51300, 'This migration is restricted to the wjzc platform database.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    IF COL_LENGTH(N'dbo.Shop', N'ShopInstanceKey') IS NULL
        ALTER TABLE dbo.Shop ADD ShopInstanceKey uniqueidentifier NULL;
    EXEC(N'UPDATE dbo.Shop SET ShopInstanceKey = NEWID() WHERE ShopInstanceKey IS NULL;');
    ALTER TABLE dbo.Shop ALTER COLUMN ShopInstanceKey uniqueidentifier NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Shop') AND name = N'UX_Shop_InstanceKey')
        EXEC(N'CREATE UNIQUE INDEX UX_Shop_InstanceKey ON dbo.Shop(ShopInstanceKey);');

    IF COL_LENGTH(N'dbo.Shop', N'DatabaseName') IS NULL
        ALTER TABLE dbo.Shop ADD DatabaseName sysname NULL;
    IF COL_LENGTH(N'dbo.Shop', N'DatabaseServer') IS NULL
        ALTER TABLE dbo.Shop ADD DatabaseServer nvarchar(256) NULL;
    IF COL_LENGTH(N'dbo.Shop', N'DatabaseProvisioningStatus') IS NULL
        ALTER TABLE dbo.Shop ADD DatabaseProvisioningStatus tinyint NOT NULL CONSTRAINT DF_Shop_DatabaseProvisioningStatus DEFAULT (0) WITH VALUES;
    IF COL_LENGTH(N'dbo.Shop', N'DatabaseProvisionedOnUtc') IS NULL
        ALTER TABLE dbo.Shop ADD DatabaseProvisionedOnUtc datetime2(3) NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Shop') AND name = N'UX_Shop_DatabaseName')
        EXEC(N'CREATE UNIQUE INDEX UX_Shop_DatabaseName ON dbo.Shop(DatabaseName) WHERE DatabaseName IS NOT NULL;');
    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.Shop') AND name = N'CK_Shop_DatabaseProvisioningStatus')
        EXEC(N'ALTER TABLE dbo.Shop ADD CONSTRAINT CK_Shop_DatabaseProvisioningStatus CHECK(DatabaseProvisioningStatus IN (0, 1, 2, 3));');

    IF COL_LENGTH(N'dbo.Product', N'ProductKey') IS NULL
        ALTER TABLE dbo.Product ADD ProductKey uniqueidentifier NULL;
    EXEC(N'UPDATE dbo.Product SET ProductKey = NEWID() WHERE ProductKey IS NULL;');
    ALTER TABLE dbo.Product ALTER COLUMN ProductKey uniqueidentifier NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Product') AND name = N'UX_Product_ProductKey')
        EXEC(N'CREATE UNIQUE INDEX UX_Product_ProductKey ON dbo.Product(ProductKey);');

    IF COL_LENGTH(N'dbo.Category', N'CategoryKey') IS NULL
        ALTER TABLE dbo.Category ADD CategoryKey uniqueidentifier NULL;
    EXEC(N'UPDATE dbo.Category SET CategoryKey = NEWID() WHERE CategoryKey IS NULL;');
    ALTER TABLE dbo.Category ALTER COLUMN CategoryKey uniqueidentifier NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Category') AND name = N'UX_Category_CategoryKey')
        EXEC(N'CREATE UNIQUE INDEX UX_Category_CategoryKey ON dbo.Category(CategoryKey);');

    IF COL_LENGTH(N'dbo.Picture', N'PictureKey') IS NULL
        ALTER TABLE dbo.Picture ADD PictureKey uniqueidentifier NULL;
    EXEC(N'UPDATE dbo.Picture SET PictureKey = NEWID() WHERE PictureKey IS NULL;');
    ALTER TABLE dbo.Picture ALTER COLUMN PictureKey uniqueidentifier NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Picture') AND name = N'UX_Picture_PictureKey')
        EXEC(N'CREATE UNIQUE INDEX UX_Picture_PictureKey ON dbo.Picture(PictureKey);');

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

SELECT N'wjzc is ready for isolated shop provisioning' AS Result;
