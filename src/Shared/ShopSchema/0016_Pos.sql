ALTER TABLE dbo.ShopInstance ADD COLUMN HostingMode text CHECK (HostingMode IN ('local','platform'));

CREATE TABLE dbo.PosTerminal (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    TerminalKey uuid NOT NULL UNIQUE,
    Name varchar(120) NOT NULL CHECK (length(btrim(Name)) > 0),
    Mode text NOT NULL CHECK (Mode IN ('local','platform')),
    WarehouseId bigint NOT NULL REFERENCES dbo.Warehouse(Id),
    TaxRate numeric(5,4) NOT NULL CHECK (TaxRate BETWEEN 0 AND 1),
    CreatedBy uuid NOT NULL,
    CreatedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE dbo.PosShift (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    ShiftKey uuid NOT NULL UNIQUE,
    TerminalId bigint NOT NULL REFERENCES dbo.PosTerminal(Id),
    OpenedBy uuid NOT NULL,
    OpenedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    OpeningCash numeric(18,4) NOT NULL CHECK (OpeningCash >= 0),
    ClosedBy uuid,
    ClosedOnUtc timestamptz,
    CountedCash numeric(18,4) CHECK (CountedCash >= 0),
    ExpectedCash numeric(18,4),
    UNIQUE(Id,TerminalId),
    CHECK ((ClosedOnUtc IS NULL AND ClosedBy IS NULL AND CountedCash IS NULL AND ExpectedCash IS NULL)
        OR (ClosedOnUtc IS NOT NULL AND ClosedBy IS NOT NULL AND CountedCash IS NOT NULL AND ExpectedCash IS NOT NULL))
);
CREATE UNIQUE INDEX UX_PosShift_Open ON dbo.PosShift(TerminalId) WHERE ClosedOnUtc IS NULL;

ALTER TABLE dbo.ShopOrder
    ALTER COLUMN PlatformOrderGroupKey DROP NOT NULL,
    ALTER COLUMN PlatformShopOrderKey DROP NOT NULL,
    DROP CONSTRAINT UQ_ShopOrder_PlatformKey,
    ADD COLUMN Channel text NOT NULL DEFAULT 'Platform',
    ADD COLUMN PosTerminalId bigint REFERENCES dbo.PosTerminal(Id),
    ADD COLUMN PosShiftId bigint,
    ADD COLUMN ReceiptNumber varchar(50) UNIQUE,
    ADD FOREIGN KEY (PosShiftId,PosTerminalId) REFERENCES dbo.PosShift(Id,TerminalId),
    ADD CONSTRAINT CK_ShopOrder_Channel CHECK (
        (Channel='Platform' AND PlatformOrderGroupKey IS NOT NULL AND PlatformShopOrderKey IS NOT NULL
            AND PosTerminalId IS NULL AND PosShiftId IS NULL AND ReceiptNumber IS NULL)
        OR (Channel='InStore' AND PlatformOrderGroupKey IS NULL AND PlatformShopOrderKey IS NULL
            AND PosTerminalId IS NOT NULL AND PosShiftId IS NOT NULL AND ReceiptNumber IS NOT NULL)
    );
CREATE UNIQUE INDEX UQ_ShopOrder_PlatformKey ON dbo.ShopOrder(PlatformShopOrderKey) WHERE PlatformShopOrderKey IS NOT NULL;

CREATE TABLE dbo.PosPayment (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    PaymentKey uuid NOT NULL UNIQUE,
    ShopOrderId bigint NOT NULL UNIQUE REFERENCES dbo.ShopOrder(Id),
    Provider text NOT NULL CHECK (Provider IN ('Manual','Sandbox')),
    Amount numeric(18,4) NOT NULL CHECK (Amount>0),
    RefundedAmount numeric(18,4) NOT NULL DEFAULT 0 CHECK (RefundedAmount BETWEEN 0 AND Amount),
    Status text GENERATED ALWAYS AS (
        CASE WHEN RefundedAmount=0 THEN 'Paid' WHEN RefundedAmount=Amount THEN 'Refunded' ELSE 'PartiallyRefunded' END
    ) STORED
);
CREATE TABLE dbo.PosPaymentTender (
    PaymentId bigint PRIMARY KEY REFERENCES dbo.PosPayment(Id),
    Method text NOT NULL CHECK (Method IN ('Cash','BankCard','AggregateQr')),
    Received numeric(18,4) NOT NULL CHECK (Received>0),
    ChangeDue numeric(18,4) NOT NULL CHECK (ChangeDue>=0 AND ChangeDue<Received),
    FundTransactionId bigint NOT NULL UNIQUE REFERENCES dbo.FundTransaction(Id)
);
CREATE TABLE dbo.PosRefund (
    SalesReturnId bigint PRIMARY KEY REFERENCES dbo.SalesReturn(Id),
    PaymentId bigint NOT NULL REFERENCES dbo.PosPayment(Id),
    ShiftId bigint NOT NULL REFERENCES dbo.PosShift(Id),
    Amount numeric(18,4) NOT NULL CHECK (Amount>0),
    FundTransactionId bigint NOT NULL UNIQUE REFERENCES dbo.FundTransaction(Id)
);
ALTER TABLE dbo.FundTransaction DROP CONSTRAINT FundTransaction_SourceType_check,
    ADD CONSTRAINT FundTransaction_SourceType_check CHECK (SourceType IN
    ('ManualReceipt','ManualPayment','PurchasePayment','Refund','Settlement','Opening','Adjustment','PosSale','PosRefund'));
