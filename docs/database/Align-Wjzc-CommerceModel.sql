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
    THROW 51100, 'This alignment is restricted to the wjzc database.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM dbo.[Order] WHERE OrderGroupId IS NULL OR CustomerId IS NULL)
        THROW 51101, 'Existing child orders must be linked to an order group and customer before columns can be required.', 1;

    ALTER TABLE dbo.[Order] ALTER COLUMN OrderGroupId bigint NOT NULL;
    ALTER TABLE dbo.[Order] ALTER COLUMN CustomerId int NOT NULL;
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Customer') AND name = N'UX_Customer_Person_Shop')
        DROP INDEX UX_Customer_Person_Shop ON dbo.Customer;
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Customer') AND name = N'IX_ShopId')
        DROP INDEX IX_ShopId ON dbo.Customer;
    ALTER TABLE dbo.Customer ALTER COLUMN ShopId int NOT NULL;
    CREATE UNIQUE INDEX UX_Customer_Person_Shop ON dbo.Customer(PersonId, ShopId);
    CREATE INDEX IX_ShopId ON dbo.Customer(ShopId);

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Category_TemplateScope')
        ALTER TABLE dbo.Category ADD CONSTRAINT CK_Category_TemplateScope CHECK(
            (ShopId IS NULL AND IsPlatformTemplate = 1 AND TemplateKey IS NOT NULL AND SourceTemplateKey IS NULL)
            OR (ShopId IS NOT NULL AND IsPlatformTemplate = 0)
        );

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Product_TemplateScope')
        ALTER TABLE dbo.Product ADD CONSTRAINT CK_Product_TemplateScope CHECK(
            (ShopId IS NULL AND IsPlatformTemplate = 1 AND TemplateKey IS NOT NULL AND SourceTemplateKey IS NULL)
            OR (ShopId IS NOT NULL AND IsPlatformTemplate = 0)
        );

    IF COL_LENGTH(N'dbo.PlatformPayment', N'CollectedShopId') IS NULL
        ALTER TABLE dbo.PlatformPayment ADD CollectedShopId int NULL;
    IF COL_LENGTH(N'dbo.PlatformPayment', N'ReconciliationStatus') IS NULL
        ALTER TABLE dbo.PlatformPayment ADD ReconciliationStatus tinyint NOT NULL CONSTRAINT DF_PlatformPayment_Reconciliation DEFAULT (0) WITH VALUES;
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_PlatformPayment_CollectedShop')
        ALTER TABLE dbo.PlatformPayment ADD CONSTRAINT FK_PlatformPayment_CollectedShop FOREIGN KEY(CollectedShopId) REFERENCES dbo.Shop(Id);

    IF OBJECT_ID(N'dbo.PaymentAllocation', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.PaymentAllocation
        (
            Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_PaymentAllocation PRIMARY KEY,
            PlatformPaymentId bigint NOT NULL,
            ShopOrderId int NOT NULL,
            WalletAccountId bigint NULL,
            Amount decimal(18,4) NOT NULL,
            CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_PaymentAllocation_Created DEFAULT SYSUTCDATETIME(),
            CONSTRAINT FK_PaymentAllocation_Payment FOREIGN KEY(PlatformPaymentId) REFERENCES dbo.PlatformPayment(Id),
            CONSTRAINT FK_PaymentAllocation_ShopOrder FOREIGN KEY(ShopOrderId) REFERENCES dbo.[Order](Id),
            CONSTRAINT FK_PaymentAllocation_WalletAccount FOREIGN KEY(WalletAccountId) REFERENCES dbo.WalletAccount(Id),
            CONSTRAINT CK_PaymentAllocation_Amount CHECK(Amount > 0)
        );
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

SELECT N'wjzc commerce model aligned' AS Result;
