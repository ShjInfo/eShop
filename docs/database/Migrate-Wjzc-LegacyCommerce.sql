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
    THROW 51000, 'This migration is restricted to the wjzc database.', 1;

IF OBJECT_ID(N'dbo.Legacy20261024_Money', N'U') IS NOT NULL
   OR OBJECT_ID(N'dbo.Legacy20261024_PvMoney', N'U') IS NOT NULL
   OR OBJECT_ID(N'dbo.Legacy20261024_Order', N'U') IS NOT NULL
   OR OBJECT_ID(N'dbo.Legacy20261024_OrderItem', N'U') IS NOT NULL
   OR OBJECT_ID(N'dbo.Legacy20261024_CheckBuyInShopVerifyResult', N'U') IS NOT NULL
    THROW 51001, 'Legacy archive tables already exist. Migration stopped to avoid overwriting archived data.', 1;

IF EXISTS (
    SELECT 1
    FROM dbo.Customer
    WHERE ShopId IS NULL
)
    THROW 51002, 'Customer rows without a ShopId exist; resolve membership ownership before migration.', 1;

IF EXISTS (
    SELECT PersonId, ShopId
    FROM dbo.Customer
    GROUP BY PersonId, ShopId
    HAVING COUNT(*) > 1
)
    THROW 51003, 'Duplicate PersonId/ShopId customer memberships exist; resolve them before adding uniqueness.', 1;

IF EXISTS (
    SELECT oi.OrderId
    FROM dbo.OrderItem oi
    JOIN dbo.Product p ON p.Id = oi.ProductId
    GROUP BY oi.OrderId
    HAVING COUNT(DISTINCT p.ShopId) <> 1 OR MIN(p.ShopId) IS NULL
)
    THROW 51004, 'A legacy child order contains products from multiple or unspecified shops.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    SELECT * INTO dbo.Legacy20261024_Money FROM dbo.Money;
    SELECT * INTO dbo.Legacy20261024_PvMoney FROM dbo.PvMoney;
    SELECT * INTO dbo.Legacy20261024_Order FROM dbo.[Order];
    SELECT * INTO dbo.Legacy20261024_OrderItem FROM dbo.OrderItem;
    SELECT * INTO dbo.Legacy20261024_CheckBuyInShopVerifyResult FROM dbo.CheckBuyInShopVerifyResult;

    DELETE FROM dbo.CheckBuyInShopVerifyResult;
    DELETE FROM dbo.OrderItem;
    DELETE FROM dbo.[Order];
    DELETE FROM dbo.Money;
    DELETE FROM dbo.PvMoney;

    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_dbo.Order_dbo.Shop_ShopId')
        ALTER TABLE dbo.[Order] DROP CONSTRAINT [FK_dbo.Order_dbo.Shop_ShopId];
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.[Order]') AND name = N'IX_ShopId')
        DROP INDEX IX_ShopId ON dbo.[Order];
    IF COL_LENGTH(N'dbo.[Order]', N'ShopId') IS NOT NULL
        ALTER TABLE dbo.[Order] DROP COLUMN ShopId;

    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Customer') AND name = N'UX_Customer_Person_Shop')
        DROP INDEX UX_Customer_Person_Shop ON dbo.Customer;
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Customer') AND name = N'IX_ShopId')
        DROP INDEX IX_ShopId ON dbo.Customer;
    ALTER TABLE dbo.Customer ALTER COLUMN ShopId int NOT NULL;
    CREATE UNIQUE INDEX UX_Customer_Person_Shop ON dbo.Customer(PersonId, ShopId);
    CREATE INDEX IX_ShopId ON dbo.Customer(ShopId);

    IF COL_LENGTH(N'dbo.Category', N'IsPlatformTemplate') IS NULL
    BEGIN
        ALTER TABLE dbo.Category ADD IsPlatformTemplate bit NOT NULL CONSTRAINT DF_Category_IsPlatformTemplate DEFAULT (0) WITH VALUES;
        EXEC(N'UPDATE dbo.Category SET IsPlatformTemplate = CASE WHEN ShopId IS NULL THEN 1 ELSE 0 END;');
    END;
    IF COL_LENGTH(N'dbo.Category', N'TemplateKey') IS NULL
        ALTER TABLE dbo.Category ADD TemplateKey uniqueidentifier NULL;
    IF COL_LENGTH(N'dbo.Category', N'SourceTemplateKey') IS NULL
        ALTER TABLE dbo.Category ADD SourceTemplateKey uniqueidentifier NULL;
    IF COL_LENGTH(N'dbo.Category', N'TemplateVersion') IS NULL
        ALTER TABLE dbo.Category ADD TemplateVersion int NOT NULL CONSTRAINT DF_Category_TemplateVersion DEFAULT (1) WITH VALUES;
    IF COL_LENGTH(N'dbo.Category', N'SourceTemplateVersion') IS NULL
        ALTER TABLE dbo.Category ADD SourceTemplateVersion int NULL;

    EXEC(N'UPDATE dbo.Category SET TemplateKey = NEWID() WHERE IsPlatformTemplate = 1 AND TemplateKey IS NULL;');
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Category') AND name = N'UX_Category_TemplateKey')
        EXEC(N'CREATE UNIQUE INDEX UX_Category_TemplateKey ON dbo.Category(TemplateKey) WHERE TemplateKey IS NOT NULL;');
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Category') AND name = N'IX_Category_SourceTemplateKey')
        EXEC(N'CREATE INDEX IX_Category_SourceTemplateKey ON dbo.Category(SourceTemplateKey) WHERE SourceTemplateKey IS NOT NULL;');
    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Category_TemplateScope')
        ALTER TABLE dbo.Category ADD CONSTRAINT CK_Category_TemplateScope CHECK(
            (ShopId IS NULL AND IsPlatformTemplate = 1 AND TemplateKey IS NOT NULL AND SourceTemplateKey IS NULL)
            OR (ShopId IS NOT NULL AND IsPlatformTemplate = 0)
        );

    IF COL_LENGTH(N'dbo.Product', N'IsPlatformTemplate') IS NULL
    BEGIN
        ALTER TABLE dbo.Product ADD IsPlatformTemplate bit NOT NULL CONSTRAINT DF_Product_IsPlatformTemplate DEFAULT (0) WITH VALUES;
        EXEC(N'UPDATE dbo.Product SET IsPlatformTemplate = CASE WHEN ShopId IS NULL THEN 1 ELSE 0 END;');
    END;
    IF COL_LENGTH(N'dbo.Product', N'TemplateKey') IS NULL
        ALTER TABLE dbo.Product ADD TemplateKey uniqueidentifier NULL;
    IF COL_LENGTH(N'dbo.Product', N'SourceTemplateKey') IS NULL
        ALTER TABLE dbo.Product ADD SourceTemplateKey uniqueidentifier NULL;
    IF COL_LENGTH(N'dbo.Product', N'TemplateVersion') IS NULL
        ALTER TABLE dbo.Product ADD TemplateVersion int NOT NULL CONSTRAINT DF_Product_TemplateVersion DEFAULT (1) WITH VALUES;
    IF COL_LENGTH(N'dbo.Product', N'SourceTemplateVersion') IS NULL
        ALTER TABLE dbo.Product ADD SourceTemplateVersion int NULL;

    EXEC(N'UPDATE dbo.Product SET TemplateKey = NEWID() WHERE IsPlatformTemplate = 1 AND TemplateKey IS NULL;');
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Product') AND name = N'UX_Product_TemplateKey')
        EXEC(N'CREATE UNIQUE INDEX UX_Product_TemplateKey ON dbo.Product(TemplateKey) WHERE TemplateKey IS NOT NULL;');
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Product') AND name = N'IX_Product_SourceTemplateKey')
        EXEC(N'CREATE INDEX IX_Product_SourceTemplateKey ON dbo.Product(SourceTemplateKey) WHERE SourceTemplateKey IS NOT NULL;');
    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_Product_TemplateScope')
        ALTER TABLE dbo.Product ADD CONSTRAINT CK_Product_TemplateScope CHECK(
            (ShopId IS NULL AND IsPlatformTemplate = 1 AND TemplateKey IS NOT NULL AND SourceTemplateKey IS NULL)
            OR (ShopId IS NOT NULL AND IsPlatformTemplate = 0)
        );

    IF OBJECT_ID(N'dbo.OrderGroup', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.OrderGroup
        (
            Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_OrderGroup PRIMARY KEY,
            OrderGroupGuid uniqueidentifier NOT NULL CONSTRAINT DF_OrderGroup_Guid DEFAULT NEWSEQUENTIALID(),
            PersonId int NOT NULL,
            CurrencyCode nvarchar(3) NOT NULL,
            Subtotal decimal(18,4) NOT NULL CONSTRAINT DF_OrderGroup_Subtotal DEFAULT (0),
            DiscountAmount decimal(18,4) NOT NULL CONSTRAINT DF_OrderGroup_Discount DEFAULT (0),
            FreightAmount decimal(18,4) NOT NULL CONSTRAINT DF_OrderGroup_Freight DEFAULT (0),
            PayableAmount decimal(18,4) NOT NULL CONSTRAINT DF_OrderGroup_Payable DEFAULT (0),
            PaymentStatus tinyint NOT NULL CONSTRAINT DF_OrderGroup_PaymentStatus DEFAULT (0),
            OrderStatus tinyint NOT NULL CONSTRAINT DF_OrderGroup_OrderStatus DEFAULT (0),
            CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_OrderGroup_Created DEFAULT SYSUTCDATETIME(),
            CONSTRAINT FK_OrderGroup_Person FOREIGN KEY(PersonId) REFERENCES dbo.Person(Id),
            CONSTRAINT UQ_OrderGroup_Guid UNIQUE(OrderGroupGuid)
        );
    END;

    IF COL_LENGTH(N'dbo.Order', N'OrderGroupId') IS NULL
        ALTER TABLE dbo.[Order] ADD OrderGroupId bigint NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Order_OrderGroup')
        ALTER TABLE dbo.[Order] ADD CONSTRAINT FK_Order_OrderGroup FOREIGN KEY(OrderGroupId) REFERENCES dbo.OrderGroup(Id);
    IF COL_LENGTH(N'dbo.Order', N'CustomerId') IS NULL
        ALTER TABLE dbo.[Order] ADD CustomerId int NOT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_Order_Customer')
        ALTER TABLE dbo.[Order] ADD CONSTRAINT FK_Order_Customer FOREIGN KEY(CustomerId) REFERENCES dbo.Customer(Id);

    IF OBJECT_ID(N'dbo.PlatformPayment', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.PlatformPayment
        (
            Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_PlatformPayment PRIMARY KEY,
            OrderGroupId bigint NOT NULL,
            PaymentMethod nvarchar(32) NOT NULL,
            Amount decimal(18,4) NOT NULL,
            CurrencyCode nvarchar(3) NOT NULL,
            PaymentStatus tinyint NOT NULL CONSTRAINT DF_PlatformPayment_Status DEFAULT (0),
            CollectedByPersonId int NULL,
            CollectedShopId int NULL,
            ReconciliationStatus tinyint NOT NULL CONSTRAINT DF_PlatformPayment_Reconciliation DEFAULT (0),
            CollectedOnUtc datetime2(3) NULL,
            Reference nvarchar(200) NULL,
            IdempotencyKey nvarchar(100) NOT NULL,
            CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_PlatformPayment_Created DEFAULT SYSUTCDATETIME(),
            CONSTRAINT FK_PlatformPayment_OrderGroup FOREIGN KEY(OrderGroupId) REFERENCES dbo.OrderGroup(Id),
            CONSTRAINT FK_PlatformPayment_Collector FOREIGN KEY(CollectedByPersonId) REFERENCES dbo.Person(Id),
            CONSTRAINT FK_PlatformPayment_CollectedShop FOREIGN KEY(CollectedShopId) REFERENCES dbo.Shop(Id),
            CONSTRAINT UQ_PlatformPayment_Idempotency UNIQUE(IdempotencyKey),
            CONSTRAINT CK_PlatformPayment_Method CHECK(PaymentMethod IN (N'Cash',N'Card',N'PlatformWallet',N'ShopWallet',N'External'))
        );
    END;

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
            CONSTRAINT CK_PaymentAllocation_Amount CHECK(Amount > 0)
        );
    END;

    IF OBJECT_ID(N'dbo.SettlementAllocation', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.SettlementAllocation
        (
            Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_SettlementAllocation PRIMARY KEY,
            OrderGroupId bigint NOT NULL,
            ShopOrderId int NOT NULL,
            ShopId int NOT NULL,
            GrossAmount decimal(18,4) NOT NULL,
            PlatformFee decimal(18,4) NOT NULL CONSTRAINT DF_SettlementAllocation_Fee DEFAULT (0),
            RefundAmount decimal(18,4) NOT NULL CONSTRAINT DF_SettlementAllocation_Refund DEFAULT (0),
            NetAmount decimal(18,4) NOT NULL,
            SettlementStatus tinyint NOT NULL CONSTRAINT DF_SettlementAllocation_Status DEFAULT (0),
            IdempotencyKey nvarchar(100) NOT NULL,
            CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_SettlementAllocation_Created DEFAULT SYSUTCDATETIME(),
            SettledOnUtc datetime2(3) NULL,
            CONSTRAINT FK_SettlementAllocation_OrderGroup FOREIGN KEY(OrderGroupId) REFERENCES dbo.OrderGroup(Id),
            CONSTRAINT FK_SettlementAllocation_ShopOrder FOREIGN KEY(ShopOrderId) REFERENCES dbo.[Order](Id),
            CONSTRAINT FK_SettlementAllocation_Shop FOREIGN KEY(ShopId) REFERENCES dbo.Shop(Id),
            CONSTRAINT UQ_SettlementAllocation_Idempotency UNIQUE(IdempotencyKey)
        );
    END;

    IF OBJECT_ID(N'dbo.WalletAccount', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.WalletAccount
        (
            Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_WalletAccount PRIMARY KEY,
            PersonGuid uniqueidentifier NOT NULL,
            WalletScope tinyint NOT NULL,
            ShopId int NULL,
            CurrencyCode nvarchar(3) NOT NULL,
            AvailableBalance decimal(18,4) NOT NULL CONSTRAINT DF_WalletAccount_Available DEFAULT (0),
            FrozenBalance decimal(18,4) NOT NULL CONSTRAINT DF_WalletAccount_Frozen DEFAULT (0),
            IsActive bit NOT NULL CONSTRAINT DF_WalletAccount_Active DEFAULT (1),
            CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_WalletAccount_Created DEFAULT SYSUTCDATETIME(),
            CONSTRAINT FK_WalletAccount_Shop FOREIGN KEY(ShopId) REFERENCES dbo.Shop(Id),
            CONSTRAINT CK_WalletAccount_Scope CHECK((WalletScope = 0 AND ShopId IS NULL) OR (WalletScope = 1 AND ShopId IS NOT NULL))
        );
        CREATE UNIQUE INDEX UX_WalletAccount_Platform ON dbo.WalletAccount(PersonGuid,CurrencyCode) WHERE WalletScope=0;
        CREATE UNIQUE INDEX UX_WalletAccount_Shop ON dbo.WalletAccount(PersonGuid,ShopId,CurrencyCode) WHERE WalletScope=1;
    END;

    IF OBJECT_ID(N'dbo.WalletTransaction', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.WalletTransaction
        (
            Id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_WalletTransaction PRIMARY KEY,
            WalletAccountId bigint NOT NULL,
            TransactionType tinyint NOT NULL,
            Amount decimal(18,4) NOT NULL,
            BalanceAfter decimal(18,4) NOT NULL,
            OrderGroupId bigint NULL,
            ShopOrderId int NULL,
            ReversalOfTransactionId bigint NULL,
            IdempotencyKey nvarchar(100) NOT NULL,
            Description nvarchar(500) NULL,
            CreatedOnUtc datetime2(3) NOT NULL CONSTRAINT DF_WalletTransaction_Created DEFAULT SYSUTCDATETIME(),
            CONSTRAINT FK_WalletTransaction_Account FOREIGN KEY(WalletAccountId) REFERENCES dbo.WalletAccount(Id),
            CONSTRAINT FK_WalletTransaction_OrderGroup FOREIGN KEY(OrderGroupId) REFERENCES dbo.OrderGroup(Id),
            CONSTRAINT FK_WalletTransaction_ShopOrder FOREIGN KEY(ShopOrderId) REFERENCES dbo.[Order](Id),
            CONSTRAINT FK_WalletTransaction_Reversal FOREIGN KEY(ReversalOfTransactionId) REFERENCES dbo.WalletTransaction(Id),
            CONSTRAINT UQ_WalletTransaction_Idempotency UNIQUE(IdempotencyKey)
        );
    END;

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_PaymentAllocation_WalletAccount')
        ALTER TABLE dbo.PaymentAllocation ADD CONSTRAINT FK_PaymentAllocation_WalletAccount FOREIGN KEY(WalletAccountId) REFERENCES dbo.WalletAccount(Id);

    IF OBJECT_ID(N'dbo.tr_Order_ValidateShopItems', N'TR') IS NULL
        EXEC(N'CREATE TRIGGER dbo.tr_Order_ValidateShopItems ON dbo.[Order] AFTER INSERT, UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (
                SELECT oi.OrderId
                FROM dbo.OrderItem oi
                JOIN inserted i ON i.Id=oi.OrderId
                JOIN dbo.Product p ON p.Id=oi.ProductId
                GROUP BY oi.OrderId
                HAVING COUNT(DISTINCT p.ShopId) <> 1 OR MIN(p.ShopId) IS NULL
            ) OR EXISTS (
                SELECT 1
                FROM inserted i
                JOIN dbo.Customer c ON c.Id=i.CustomerId
                JOIN dbo.OrderItem oi ON oi.OrderId=i.Id
                JOIN dbo.Product p ON p.Id=oi.ProductId
                WHERE c.ShopId IS NULL OR c.ShopId<>p.ShopId
            )
            BEGIN
                RAISERROR(''A child order must contain products and customer membership from one shop.'',16,1);
                ROLLBACK TRANSACTION;
                RETURN;
            END;
        END;');

    IF OBJECT_ID(N'dbo.tr_OrderItem_ValidateShop', N'TR') IS NULL
        EXEC(N'CREATE TRIGGER dbo.tr_OrderItem_ValidateShop ON dbo.OrderItem AFTER INSERT, UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF EXISTS (
                SELECT oi.OrderId
                FROM dbo.OrderItem oi
                JOIN inserted i ON i.OrderId=oi.OrderId
                JOIN dbo.Product p ON p.Id=oi.ProductId
                GROUP BY oi.OrderId
                HAVING COUNT(DISTINCT p.ShopId) <> 1 OR MIN(p.ShopId) IS NULL
            ) OR EXISTS (
                SELECT 1
                FROM inserted i
                JOIN dbo.[Order] o ON o.Id=i.OrderId
                JOIN dbo.Customer c ON c.Id=o.CustomerId
                JOIN dbo.Product p ON p.Id=i.ProductId
                WHERE c.ShopId IS NULL OR c.ShopId<>p.ShopId
            )
            BEGIN
                RAISERROR(''All child order items and customer membership must resolve to one shop.'',16,1);
                ROLLBACK TRANSACTION;
                RETURN;
            END;
        END;');

    IF OBJECT_ID(N'dbo.tr_Product_PreventShopTransferWithOrders', N'TR') IS NULL
        EXEC(N'CREATE TRIGGER dbo.tr_Product_PreventShopTransferWithOrders ON dbo.Product AFTER UPDATE AS
        BEGIN
            SET NOCOUNT ON;
            IF UPDATE(ShopId) AND EXISTS (
                SELECT 1 FROM inserted i
                JOIN deleted d ON d.Id=i.Id
                JOIN dbo.OrderItem oi ON oi.ProductId=i.Id
                WHERE ISNULL(i.ShopId,-1)<>ISNULL(d.ShopId,-1)
            )
            BEGIN
                RAISERROR(''Product shop ownership cannot change after the product is ordered.'',16,1);
                ROLLBACK TRANSACTION;
                RETURN;
            END;
        END;');

    IF (SELECT COUNT_BIG(*) FROM dbo.Store) <> 1
        THROW 51005, 'Store row count changed unexpectedly; migration stopped.', 1;

    IF EXISTS (SELECT 1 FROM dbo.Money) OR EXISTS (SELECT 1 FROM dbo.PvMoney) OR EXISTS (SELECT 1 FROM dbo.[Order]) OR EXISTS (SELECT 1 FROM dbo.OrderItem)
        THROW 51006, 'Legacy operational records remain after cleanup.', 1;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

SELECT N'wjzc migration complete' AS Result,
       (SELECT COUNT_BIG(*) FROM dbo.Store) AS StoreRows,
       (SELECT COUNT_BIG(*) FROM dbo.Shop) AS ShopRows,
       (SELECT COUNT_BIG(*) FROM dbo.Person) AS PersonRows,
       (SELECT COUNT_BIG(*) FROM dbo.Customer) AS CustomerRows,
       (SELECT COUNT_BIG(*) FROM dbo.Legacy20261024_Money) AS ArchivedMoneyRows,
       (SELECT COUNT_BIG(*) FROM dbo.Legacy20261024_PvMoney) AS ArchivedPvMoneyRows,
       (SELECT COUNT_BIG(*) FROM dbo.Legacy20261024_Order) AS ArchivedOrderRows,
       (SELECT COUNT_BIG(*) FROM dbo.Legacy20261024_OrderItem) AS ArchivedOrderItemRows,
       (SELECT COUNT_BIG(*) FROM dbo.[Order] WHERE OrderGroupId IS NOT NULL) AS LinkedShopOrderRows;
