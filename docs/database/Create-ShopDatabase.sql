:on error exit

-- Creates one isolated SQL Server database for one shop.
-- Run this file through New-ShopDatabase.ps1. The wrapper validates and escapes
-- SQLCMD variables before this script sees them.

USE [master];
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @DatabaseName sysname = N'$(ShopDatabaseName)';
DECLARE @GlobalShopId int = TRY_CONVERT(int, N'$(GlobalShopId)');
DECLARE @PlatformStoreId int = TRY_CONVERT(int, N'$(PlatformStoreId)');
DECLARE @ShopInstanceKey uniqueidentifier = TRY_CONVERT(uniqueidentifier, N'$(ShopInstanceKey)');
DECLARE @OwnerGlobalPersonId uniqueidentifier = TRY_CONVERT(uniqueidentifier, N'$(OwnerGlobalPersonId)');
DECLARE @OwnerUsername nvarchar(1000) = N'$(OwnerUsername)';

IF LEN(@DatabaseName) NOT BETWEEN 3 AND 63
    THROW 51200, 'Shop database name must contain between 3 and 63 characters.', 1;

IF NOT ((UNICODE(LEFT(@DatabaseName, 1)) BETWEEN 65 AND 90)
    OR (UNICODE(LEFT(@DatabaseName, 1)) BETWEEN 97 AND 122))
    THROW 51201, 'Shop database name must begin with an ASCII letter.', 1;

IF @DatabaseName COLLATE Latin1_General_100_BIN2 LIKE N'%[^A-Za-z0-9_]%'
    THROW 51202, 'Shop database name may contain only ASCII letters, numbers, and underscore.', 1;

IF @GlobalShopId IS NULL OR @GlobalShopId <= 0
    THROW 51203, 'GlobalShopId must be a positive integer.', 1;

IF @PlatformStoreId IS NULL OR @PlatformStoreId <= 0
    THROW 51204, 'PlatformStoreId must be a positive integer.', 1;

IF @ShopInstanceKey IS NULL
    THROW 51205, 'ShopInstanceKey must be a valid non-empty GUID.', 1;

IF @ShopInstanceKey = '00000000-0000-0000-0000-000000000000'
    THROW 51206, 'ShopInstanceKey must not be the empty GUID.', 1;

IF @OwnerGlobalPersonId IS NULL OR @OwnerGlobalPersonId = '00000000-0000-0000-0000-000000000000'
    THROW 51208, 'OwnerGlobalPersonId must be a valid non-empty GUID.', 1;

IF LEN(LTRIM(RTRIM(@OwnerUsername))) = 0
    THROW 51209, 'OwnerUsername is required for shop API authorization.', 1;

IF DB_ID(@DatabaseName) IS NOT NULL
    THROW 51207, 'The target shop database already exists. It will not be overwritten.', 1;

DECLARE @CreateSql nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@DatabaseName) + N';';
EXEC sys.sp_executesql @CreateSql;

DECLARE @OptionsSql nvarchar(max) =
    N'ALTER DATABASE ' + QUOTENAME(@DatabaseName) + N' SET RECOVERY SIMPLE;' +
    N'ALTER DATABASE ' + QUOTENAME(@DatabaseName) + N' SET AUTO_CLOSE OFF;' +
    N'ALTER DATABASE ' + QUOTENAME(@DatabaseName) + N' SET AUTO_SHRINK OFF;' +
    N'ALTER DATABASE ' + QUOTENAME(@DatabaseName) + N' SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;' +
    N'ALTER DATABASE ' + QUOTENAME(@DatabaseName) + N' SET ALLOW_SNAPSHOT_ISOLATION ON;';
EXEC sys.sp_executesql @OptionsSql;
GO

USE [$(ShopDatabaseName)];
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

BEGIN TRY
    BEGIN TRANSACTION;

    CREATE TABLE dbo.DatabaseVersion
    (
        Version int NOT NULL CONSTRAINT PK_DatabaseVersion PRIMARY KEY,
        Description nvarchar(400) NOT NULL,
        AppliedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_DatabaseVersion_Applied DEFAULT SYSUTCDATETIME()
    );

    CREATE TABLE dbo.ShopInstance
    (
        Id tinyint NOT NULL CONSTRAINT PK_ShopInstance PRIMARY KEY,
        ShopInstanceKey uniqueidentifier NOT NULL,
        GlobalShopId int NOT NULL,
        PlatformStoreId int NOT NULL,
        OwnerGlobalPersonId uniqueidentifier NOT NULL,
        OwnerUsername nvarchar(1000) NOT NULL,
        Name nvarchar(400) NOT NULL,
        PlatformBaseUrl nvarchar(2048) NOT NULL,
        DefaultCurrencyCode nvarchar(3) NOT NULL CONSTRAINT DF_ShopInstance_Currency DEFAULT N'CNY',
        IsActive bit NOT NULL CONSTRAINT DF_ShopInstance_Active DEFAULT (1),
        CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_ShopInstance_Created DEFAULT SYSUTCDATETIME(),
        UpdatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_ShopInstance_Updated DEFAULT SYSUTCDATETIME(),
        RowVersion rowversion NOT NULL,
        CONSTRAINT UQ_ShopInstance_Key UNIQUE(ShopInstanceKey),
        CONSTRAINT UQ_ShopInstance_GlobalShop UNIQUE(GlobalShopId),
        CONSTRAINT CK_ShopInstance_Singleton CHECK(Id = 1),
        CONSTRAINT CK_ShopInstance_GlobalShop CHECK(GlobalShopId > 0),
        CONSTRAINT CK_ShopInstance_PlatformStore CHECK(PlatformStoreId > 0),
        CONSTRAINT CK_ShopInstance_Currency CHECK(
            LEN(DefaultCurrencyCode) = 3
            AND DefaultCurrencyCode COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^A-Z]%')
    );

    CREATE TABLE dbo.Customer
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Customer PRIMARY KEY,
        CustomerKey uniqueidentifier NOT NULL CONSTRAINT DF_Customer_Key DEFAULT NEWSEQUENTIALID(),
        GlobalPersonId uniqueidentifier NOT NULL,
        CustomerNumber nvarchar(50) NULL,
        Status tinyint NOT NULL CONSTRAINT DF_Customer_Status DEFAULT (1),
        JoinedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_Customer_Joined DEFAULT SYSUTCDATETIME(),
        LastSynchronizedOnUtc datetime2(3) NULL,
        RowVersion rowversion NOT NULL,
        CONSTRAINT UQ_Customer_Key UNIQUE(CustomerKey),
        CONSTRAINT UQ_Customer_GlobalPerson UNIQUE(GlobalPersonId),
        CONSTRAINT CK_Customer_Status CHECK(Status IN (0, 1, 2))
    );
    CREATE UNIQUE INDEX UX_Customer_Number ON dbo.Customer(CustomerNumber) WHERE CustomerNumber IS NOT NULL;

    CREATE TABLE dbo.Category
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Category PRIMARY KEY,
        CategoryKey uniqueidentifier NOT NULL CONSTRAINT DF_Category_Key DEFAULT NEWSEQUENTIALID(),
        SourceTemplateKey uniqueidentifier NULL,
        SourceTemplateVersion int NULL,
        ParentCategoryId bigint NULL,
        Name nvarchar(400) NOT NULL,
        Description nvarchar(max) NULL,
        DisplayOrder int NOT NULL CONSTRAINT DF_Category_DisplayOrder DEFAULT (0),
        Published bit NOT NULL CONSTRAINT DF_Category_Published DEFAULT (1),
        CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_Category_Created DEFAULT SYSUTCDATETIME(),
        UpdatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_Category_Updated DEFAULT SYSUTCDATETIME(),
        RowVersion rowversion NOT NULL,
        CONSTRAINT UQ_Category_Key UNIQUE(CategoryKey),
        CONSTRAINT FK_Category_Parent FOREIGN KEY(ParentCategoryId) REFERENCES dbo.Category(Id),
        CONSTRAINT CK_Category_TemplateSource CHECK(
            (SourceTemplateKey IS NULL AND SourceTemplateVersion IS NULL)
            OR (SourceTemplateKey IS NOT NULL AND SourceTemplateVersion > 0))
    );
    CREATE INDEX IX_Category_Parent ON dbo.Category(ParentCategoryId);
    CREATE INDEX IX_Category_SourceTemplate ON dbo.Category(SourceTemplateKey) WHERE SourceTemplateKey IS NOT NULL;

    CREATE TABLE dbo.Product
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Product PRIMARY KEY,
        ProductKey uniqueidentifier NOT NULL CONSTRAINT DF_Product_Key DEFAULT NEWSEQUENTIALID(),
        SourceTemplateKey uniqueidentifier NULL,
        SourceTemplateVersion int NULL,
        Sku nvarchar(100) NULL,
        Gtin nvarchar(50) NULL,
        Name nvarchar(400) NOT NULL,
        ShortDescription nvarchar(max) NULL,
        FullDescription nvarchar(max) NULL,
        Price decimal(18,4) NOT NULL CONSTRAINT DF_Product_Price DEFAULT (0),
        OldPrice decimal(18,4) NULL,
        Cost decimal(18,4) NULL,
        StockQuantity decimal(18,4) NOT NULL CONSTRAINT DF_Product_Stock DEFAULT (0),
        TrackInventory bit NOT NULL CONSTRAINT DF_Product_TrackInventory DEFAULT (1),
        Published bit NOT NULL CONSTRAINT DF_Product_Published DEFAULT (0),
        Deleted bit NOT NULL CONSTRAINT DF_Product_Deleted DEFAULT (0),
        CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_Product_Created DEFAULT SYSUTCDATETIME(),
        UpdatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_Product_Updated DEFAULT SYSUTCDATETIME(),
        RowVersion rowversion NOT NULL,
        CONSTRAINT UQ_Product_Key UNIQUE(ProductKey),
        CONSTRAINT CK_Product_TemplateSource CHECK(
            (SourceTemplateKey IS NULL AND SourceTemplateVersion IS NULL)
            OR (SourceTemplateKey IS NOT NULL AND SourceTemplateVersion > 0)),
        CONSTRAINT CK_Product_Prices CHECK(Price >= 0 AND (OldPrice IS NULL OR OldPrice >= 0) AND (Cost IS NULL OR Cost >= 0))
    );
    CREATE INDEX IX_Product_Sku ON dbo.Product(Sku) WHERE Sku IS NOT NULL AND Deleted = 0;
    CREATE INDEX IX_Product_SourceTemplate ON dbo.Product(SourceTemplateKey) WHERE SourceTemplateKey IS NOT NULL;
    CREATE INDEX IX_Product_Published ON dbo.Product(Published, Deleted, Name);

    CREATE TABLE dbo.ProductCategory
    (
        ProductId bigint NOT NULL,
        CategoryId bigint NOT NULL,
        DisplayOrder int NOT NULL CONSTRAINT DF_ProductCategory_DisplayOrder DEFAULT (0),
        CONSTRAINT PK_ProductCategory PRIMARY KEY(ProductId, CategoryId),
        CONSTRAINT FK_ProductCategory_Product FOREIGN KEY(ProductId) REFERENCES dbo.Product(Id) ON DELETE CASCADE,
        CONSTRAINT FK_ProductCategory_Category FOREIGN KEY(CategoryId) REFERENCES dbo.Category(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_ProductCategory_Category ON dbo.ProductCategory(CategoryId, DisplayOrder);

    CREATE TABLE dbo.ProductAttribute
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProductAttribute PRIMARY KEY,
        AttributeKey uniqueidentifier NOT NULL CONSTRAINT DF_ProductAttribute_Key DEFAULT NEWSEQUENTIALID(),
        Name nvarchar(200) NOT NULL,
        Description nvarchar(1000) NULL,
        CONSTRAINT UQ_ProductAttribute_Key UNIQUE(AttributeKey)
    );

    CREATE TABLE dbo.ProductAttributeValue
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProductAttributeValue PRIMARY KEY,
        ProductId bigint NOT NULL,
        ProductAttributeId bigint NOT NULL,
        ValueKey uniqueidentifier NOT NULL CONSTRAINT DF_ProductAttributeValue_Key DEFAULT NEWSEQUENTIALID(),
        Value nvarchar(400) NOT NULL,
        PriceAdjustment decimal(18,4) NOT NULL CONSTRAINT DF_ProductAttributeValue_Price DEFAULT (0),
        StockQuantity decimal(18,4) NULL,
        DisplayOrder int NOT NULL CONSTRAINT DF_ProductAttributeValue_DisplayOrder DEFAULT (0),
        CONSTRAINT UQ_ProductAttributeValue_Key UNIQUE(ValueKey),
        CONSTRAINT FK_ProductAttributeValue_Product FOREIGN KEY(ProductId) REFERENCES dbo.Product(Id) ON DELETE CASCADE,
        CONSTRAINT FK_ProductAttributeValue_Attribute FOREIGN KEY(ProductAttributeId) REFERENCES dbo.ProductAttribute(Id),
        CONSTRAINT UQ_ProductAttributeValue UNIQUE(ProductId, ProductAttributeId, Value),
        CONSTRAINT CK_ProductAttributeValue_Stock CHECK(StockQuantity IS NULL OR StockQuantity >= 0)
    );
    CREATE INDEX IX_ProductAttributeValue_Product ON dbo.ProductAttributeValue(ProductId, DisplayOrder);

    CREATE TABLE dbo.ImageAsset
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ImageAsset PRIMARY KEY,
        ImageKey uniqueidentifier NOT NULL CONSTRAINT DF_ImageAsset_Key DEFAULT NEWSEQUENTIALID(),
        SourcePictureKey uniqueidentifier NULL,
        OwnerType nvarchar(20) NOT NULL,
        OwnerKey uniqueidentifier NOT NULL,
        StorageProvider nvarchar(40) NOT NULL CONSTRAINT DF_ImageAsset_Provider DEFAULT N'MinIO',
        BucketName nvarchar(100) NOT NULL,
        ObjectKey nvarchar(700) NOT NULL,
        MimeType nvarchar(100) NOT NULL,
        Width int NULL,
        Height int NULL,
        Length bigint NULL,
        Variant nvarchar(40) NOT NULL CONSTRAINT DF_ImageAsset_Variant DEFAULT N'original',
        DisplayOrder int NOT NULL CONSTRAINT DF_ImageAsset_DisplayOrder DEFAULT (0),
        AltText nvarchar(400) NULL,
        ContentHash nvarchar(128) NULL,
        CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_ImageAsset_Created DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_ImageAsset_Key UNIQUE(ImageKey),
        CONSTRAINT UQ_ImageAsset_Object UNIQUE(StorageProvider, BucketName, ObjectKey),
        CONSTRAINT CK_ImageAsset_OwnerType CHECK(OwnerType IN (N'Shop', N'Category', N'Product')),
        CONSTRAINT CK_ImageAsset_Dimensions CHECK((Width IS NULL OR Width > 0) AND (Height IS NULL OR Height > 0) AND (Length IS NULL OR Length >= 0))
    );
    CREATE INDEX IX_ImageAsset_Owner ON dbo.ImageAsset(OwnerType, OwnerKey, DisplayOrder);
    CREATE UNIQUE INDEX UX_ImageAsset_SourceVariant
        ON dbo.ImageAsset(SourcePictureKey, OwnerType, OwnerKey, Variant)
        WHERE SourcePictureKey IS NOT NULL;

    CREATE TABLE dbo.ShopOrder
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ShopOrder PRIMARY KEY,
        ShopOrderKey uniqueidentifier NOT NULL CONSTRAINT DF_ShopOrder_Key DEFAULT NEWSEQUENTIALID(),
        PlatformOrderGroupKey uniqueidentifier NOT NULL,
        PlatformShopOrderKey uniqueidentifier NOT NULL,
        CustomerId bigint NULL,
        GlobalPersonId uniqueidentifier NULL,
        OrderNumber nvarchar(50) NOT NULL,
        CurrencyCode nvarchar(3) NOT NULL,
        Subtotal decimal(18,4) NOT NULL,
        DiscountAmount decimal(18,4) NOT NULL CONSTRAINT DF_ShopOrder_Discount DEFAULT (0),
        FreightAmount decimal(18,4) NOT NULL CONSTRAINT DF_ShopOrder_Freight DEFAULT (0),
        TaxAmount decimal(18,4) NOT NULL CONSTRAINT DF_ShopOrder_Tax DEFAULT (0),
        PayableAmount decimal(18,4) NOT NULL,
        OrderStatus tinyint NOT NULL CONSTRAINT DF_ShopOrder_Status DEFAULT (0),
        PaymentStatus tinyint NOT NULL CONSTRAINT DF_ShopOrder_PaymentStatus DEFAULT (0),
        FulfillmentStatus tinyint NOT NULL CONSTRAINT DF_ShopOrder_FulfillmentStatus DEFAULT (0),
        BillingAddressJson nvarchar(max) NULL,
        ShippingAddressJson nvarchar(max) NULL,
        CustomerNote nvarchar(2000) NULL,
        CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_ShopOrder_Created DEFAULT SYSUTCDATETIME(),
        UpdatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_ShopOrder_Updated DEFAULT SYSUTCDATETIME(),
        RowVersion rowversion NOT NULL,
        CONSTRAINT UQ_ShopOrder_Key UNIQUE(ShopOrderKey),
        CONSTRAINT UQ_ShopOrder_PlatformKey UNIQUE(PlatformShopOrderKey),
        CONSTRAINT UQ_ShopOrder_Number UNIQUE(OrderNumber),
        CONSTRAINT FK_ShopOrder_Customer FOREIGN KEY(CustomerId) REFERENCES dbo.Customer(Id),
        CONSTRAINT CK_ShopOrder_Customer CHECK(CustomerId IS NOT NULL OR GlobalPersonId IS NULL),
        CONSTRAINT CK_ShopOrder_Currency CHECK(LEN(CurrencyCode) = 3 AND CurrencyCode COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^A-Z]%'),
        CONSTRAINT CK_ShopOrder_Amounts CHECK(Subtotal >= 0 AND DiscountAmount >= 0 AND FreightAmount >= 0 AND TaxAmount >= 0 AND PayableAmount >= 0),
        CONSTRAINT CK_ShopOrder_BillingJson CHECK(BillingAddressJson IS NULL OR ISJSON(BillingAddressJson) = 1),
        CONSTRAINT CK_ShopOrder_ShippingJson CHECK(ShippingAddressJson IS NULL OR ISJSON(ShippingAddressJson) = 1)
    );
    CREATE INDEX IX_ShopOrder_OrderGroup ON dbo.ShopOrder(PlatformOrderGroupKey);
    CREATE INDEX IX_ShopOrder_Customer ON dbo.ShopOrder(CustomerId, CreatedOnUtc DESC);
    CREATE INDEX IX_ShopOrder_Status ON dbo.ShopOrder(OrderStatus, PaymentStatus, CreatedOnUtc);

    CREATE TABLE dbo.ShopOrderItem
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ShopOrderItem PRIMARY KEY,
        ShopOrderId bigint NOT NULL,
        ProductId bigint NULL,
        ProductKey uniqueidentifier NOT NULL,
        Sku nvarchar(100) NULL,
        ProductName nvarchar(400) NOT NULL,
        AttributeSnapshotJson nvarchar(max) NULL,
        UnitPrice decimal(18,4) NOT NULL,
        Quantity decimal(18,4) NOT NULL,
        DiscountAmount decimal(18,4) NOT NULL CONSTRAINT DF_ShopOrderItem_Discount DEFAULT (0),
        TaxAmount decimal(18,4) NOT NULL CONSTRAINT DF_ShopOrderItem_Tax DEFAULT (0),
        LineTotal decimal(18,4) NOT NULL,
        CONSTRAINT FK_ShopOrderItem_Order FOREIGN KEY(ShopOrderId) REFERENCES dbo.ShopOrder(Id) ON DELETE CASCADE,
        CONSTRAINT FK_ShopOrderItem_Product FOREIGN KEY(ProductId) REFERENCES dbo.Product(Id) ON DELETE SET NULL,
        CONSTRAINT CK_ShopOrderItem_Amounts CHECK(UnitPrice >= 0 AND Quantity > 0 AND DiscountAmount >= 0 AND TaxAmount >= 0 AND LineTotal >= 0),
        CONSTRAINT CK_ShopOrderItem_AttributesJson CHECK(AttributeSnapshotJson IS NULL OR ISJSON(AttributeSnapshotJson) = 1)
    );
    CREATE INDEX IX_ShopOrderItem_Order ON dbo.ShopOrderItem(ShopOrderId);
    CREATE INDEX IX_ShopOrderItem_ProductKey ON dbo.ShopOrderItem(ProductKey);

    CREATE TABLE dbo.WalletAccount
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_WalletAccount PRIMARY KEY,
        CustomerId bigint NOT NULL,
        CurrencyCode nvarchar(3) NOT NULL,
        AvailableBalance decimal(18,4) NOT NULL CONSTRAINT DF_WalletAccount_Available DEFAULT (0),
        FrozenBalance decimal(18,4) NOT NULL CONSTRAINT DF_WalletAccount_Frozen DEFAULT (0),
        IsActive bit NOT NULL CONSTRAINT DF_WalletAccount_Active DEFAULT (1),
        CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_WalletAccount_Created DEFAULT SYSUTCDATETIME(),
        UpdatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_WalletAccount_Updated DEFAULT SYSUTCDATETIME(),
        RowVersion rowversion NOT NULL,
        CONSTRAINT FK_WalletAccount_Customer FOREIGN KEY(CustomerId) REFERENCES dbo.Customer(Id),
        CONSTRAINT UQ_WalletAccount_CustomerCurrency UNIQUE(CustomerId, CurrencyCode),
        CONSTRAINT CK_WalletAccount_Currency CHECK(LEN(CurrencyCode) = 3 AND CurrencyCode COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^A-Z]%'),
        CONSTRAINT CK_WalletAccount_Balances CHECK(AvailableBalance >= 0 AND FrozenBalance >= 0)
    );

    CREATE TABLE dbo.WalletTransaction
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_WalletTransaction PRIMARY KEY,
        WalletAccountId bigint NOT NULL,
        TransactionType nvarchar(24) NOT NULL,
        Amount decimal(18,4) NOT NULL,
        AvailableBalanceAfter decimal(18,4) NOT NULL,
        FrozenBalanceAfter decimal(18,4) NOT NULL,
        PlatformOrderGroupKey uniqueidentifier NULL,
        PlatformShopOrderKey uniqueidentifier NULL,
        ReversalOfTransactionId bigint NULL,
        IdempotencyKey nvarchar(100) NOT NULL,
        Description nvarchar(500) NULL,
        CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_WalletTransaction_Created DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_WalletTransaction_Account FOREIGN KEY(WalletAccountId) REFERENCES dbo.WalletAccount(Id),
        CONSTRAINT FK_WalletTransaction_Reversal FOREIGN KEY(ReversalOfTransactionId) REFERENCES dbo.WalletTransaction(Id),
        CONSTRAINT UQ_WalletTransaction_Idempotency UNIQUE(IdempotencyKey),
        CONSTRAINT CK_WalletTransaction_Type CHECK(TransactionType IN (N'Credit', N'Reserve', N'Capture', N'Release', N'Debit', N'Reversal', N'Adjustment')),
        CONSTRAINT CK_WalletTransaction_Amount CHECK(Amount <> 0 AND AvailableBalanceAfter >= 0 AND FrozenBalanceAfter >= 0)
    );
    CREATE INDEX IX_WalletTransaction_Account ON dbo.WalletTransaction(WalletAccountId, CreatedOnUtc DESC);
    CREATE INDEX IX_WalletTransaction_Order ON dbo.WalletTransaction(PlatformOrderGroupKey, PlatformShopOrderKey);

    CREATE TABLE dbo.PaymentAllocationMirror
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_PaymentAllocationMirror PRIMARY KEY,
        AllocationKey uniqueidentifier NOT NULL,
        PlatformPaymentKey uniqueidentifier NOT NULL,
        PlatformOrderGroupKey uniqueidentifier NOT NULL,
        PlatformShopOrderKey uniqueidentifier NOT NULL,
        PaymentMethod nvarchar(32) NOT NULL,
        Amount decimal(18,4) NOT NULL,
        CurrencyCode nvarchar(3) NOT NULL,
        PaymentStatus tinyint NOT NULL,
        PlatformCreatedOnUtc datetime2(3) NOT NULL,
        SynchronizedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_PaymentAllocationMirror_Synchronized DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_PaymentAllocationMirror_Key UNIQUE(AllocationKey),
        CONSTRAINT CK_PaymentAllocationMirror_Amount CHECK(Amount > 0),
        CONSTRAINT CK_PaymentAllocationMirror_Currency CHECK(LEN(CurrencyCode) = 3 AND CurrencyCode COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^A-Z]%')
    );
    CREATE INDEX IX_PaymentAllocationMirror_Order ON dbo.PaymentAllocationMirror(PlatformOrderGroupKey, PlatformShopOrderKey);

    CREATE TABLE dbo.CashCollection
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_CashCollection PRIMARY KEY,
        CollectionKey uniqueidentifier NOT NULL CONSTRAINT DF_CashCollection_Key DEFAULT NEWSEQUENTIALID(),
        PlatformOrderGroupKey uniqueidentifier NOT NULL,
        PlatformShopOrderKey uniqueidentifier NOT NULL,
        Amount decimal(18,4) NOT NULL,
        CurrencyCode nvarchar(3) NOT NULL,
        CollectedByGlobalPersonId uniqueidentifier NOT NULL,
        CollectedOnUtc datetime2(3) NOT NULL,
        ReconciliationStatus tinyint NOT NULL CONSTRAINT DF_CashCollection_Reconciliation DEFAULT (0),
        PlatformPaymentKey uniqueidentifier NULL,
        ReconciledOnUtc datetime2(3) NULL,
        Note nvarchar(1000) NULL,
        CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_CashCollection_Created DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_CashCollection_Key UNIQUE(CollectionKey),
        CONSTRAINT CK_CashCollection_Amount CHECK(Amount > 0),
        CONSTRAINT CK_CashCollection_Currency CHECK(LEN(CurrencyCode) = 3 AND CurrencyCode COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^A-Z]%'),
        CONSTRAINT CK_CashCollection_Reconciliation CHECK(ReconciliationStatus IN (0, 1, 2, 3)),
        CONSTRAINT CK_CashCollection_Reconciled CHECK(
            (ReconciliationStatus IN (0, 1) AND ReconciledOnUtc IS NULL)
            OR (ReconciliationStatus IN (2, 3)))
    );
    CREATE INDEX IX_CashCollection_Reconciliation ON dbo.CashCollection(ReconciliationStatus, CollectedOnUtc);

    CREATE TABLE dbo.SettlementMirror
    (
        Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_SettlementMirror PRIMARY KEY,
        SettlementKey uniqueidentifier NOT NULL,
        PlatformOrderGroupKey uniqueidentifier NOT NULL,
        PlatformShopOrderKey uniqueidentifier NOT NULL,
        GrossAmount decimal(18,4) NOT NULL,
        PlatformFee decimal(18,4) NOT NULL CONSTRAINT DF_SettlementMirror_Fee DEFAULT (0),
        RefundAmount decimal(18,4) NOT NULL CONSTRAINT DF_SettlementMirror_Refund DEFAULT (0),
        NetAmount decimal(18,4) NOT NULL,
        CurrencyCode nvarchar(3) NOT NULL,
        SettlementStatus tinyint NOT NULL CONSTRAINT DF_SettlementMirror_Status DEFAULT (0),
        PlatformCreatedOnUtc datetime2(3) NOT NULL,
        SettledOnUtc datetime2(3) NULL,
        SynchronizedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_SettlementMirror_Synchronized DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_SettlementMirror_Key UNIQUE(SettlementKey),
        CONSTRAINT CK_SettlementMirror_Amounts CHECK(GrossAmount >= 0 AND PlatformFee >= 0 AND RefundAmount >= 0),
        CONSTRAINT CK_SettlementMirror_Currency CHECK(LEN(CurrencyCode) = 3 AND CurrencyCode COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^A-Z]%')
    );
    CREATE INDEX IX_SettlementMirror_Order ON dbo.SettlementMirror(PlatformOrderGroupKey, PlatformShopOrderKey);

    CREATE TABLE dbo.InboxMessage
    (
        MessageId uniqueidentifier NOT NULL CONSTRAINT PK_InboxMessage PRIMARY KEY,
        MessageType nvarchar(300) NOT NULL,
        Payload nvarchar(max) NOT NULL,
        OccurredOnUtc datetime2(3) NOT NULL,
        ReceivedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_InboxMessage_Received DEFAULT SYSUTCDATETIME(),
        ProcessedOnUtc datetime2(3) NULL,
        AttemptCount int NOT NULL CONSTRAINT DF_InboxMessage_Attempts DEFAULT (0),
        LastError nvarchar(2000) NULL,
        CONSTRAINT CK_InboxMessage_Payload CHECK(ISJSON(Payload) = 1),
        CONSTRAINT CK_InboxMessage_Attempts CHECK(AttemptCount >= 0)
    );
    CREATE INDEX IX_InboxMessage_Pending ON dbo.InboxMessage(ProcessedOnUtc, ReceivedOnUtc);

    CREATE TABLE dbo.OutboxMessage
    (
        MessageId uniqueidentifier NOT NULL CONSTRAINT PK_OutboxMessage PRIMARY KEY,
        MessageType nvarchar(300) NOT NULL,
        Payload nvarchar(max) NOT NULL,
        OccurredOnUtc datetime2(3) NOT NULL CONSTRAINT DF_OutboxMessage_Occurred DEFAULT SYSUTCDATETIME(),
        PublishedOnUtc datetime2(3) NULL,
        AttemptCount int NOT NULL CONSTRAINT DF_OutboxMessage_Attempts DEFAULT (0),
        LastError nvarchar(2000) NULL,
        CONSTRAINT CK_OutboxMessage_Payload CHECK(ISJSON(Payload) = 1),
        CONSTRAINT CK_OutboxMessage_Attempts CHECK(AttemptCount >= 0)
    );
    CREATE INDEX IX_OutboxMessage_Pending ON dbo.OutboxMessage(PublishedOnUtc, OccurredOnUtc);

    INSERT dbo.ShopInstance
        (Id, ShopInstanceKey, GlobalShopId, PlatformStoreId, OwnerGlobalPersonId, OwnerUsername, Name, PlatformBaseUrl)
    VALUES
        (1, CONVERT(uniqueidentifier, N'$(ShopInstanceKey)'), $(GlobalShopId), $(PlatformStoreId),
         CONVERT(uniqueidentifier, N'$(OwnerGlobalPersonId)'),
         N'$(OwnerUsername)',
         N'$(ShopName)', N'$(PlatformBaseUrl)');

    INSERT dbo.DatabaseVersion(Version, Description)
    VALUES (1, N'Initial isolated shop database schema');

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

SELECT
    DB_NAME() AS DatabaseName,
    ShopInstanceKey,
    GlobalShopId,
    PlatformStoreId,
    OwnerGlobalPersonId,
    OwnerUsername,
    Name,
    PlatformBaseUrl,
    DefaultCurrencyCode
FROM dbo.ShopInstance
WHERE Id = 1;
GO
