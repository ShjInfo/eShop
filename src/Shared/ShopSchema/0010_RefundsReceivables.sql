ALTER TABLE dbo.ShopOrder
    ADD COLUMN PaidOnUtc timestamptz,
    ADD COLUMN ConfirmedPaidAmount numeric(18,4) NOT NULL DEFAULT 0 CHECK (ConfirmedPaidAmount >= 0),
    ADD COLUMN PrepaidAmount numeric(18,4) NOT NULL DEFAULT 0 CHECK (PrepaidAmount >= 0),
    ADD COLUMN RefundedAmount numeric(18,4) NOT NULL DEFAULT 0 CHECK (RefundedAmount >= 0),
    ADD COLUMN RefundStatus smallint NOT NULL DEFAULT 0 CHECK (RefundStatus IN (0,1,2)),
    ADD CONSTRAINT CK_ShopOrder_RefundBalance CHECK (RefundedAmount + PrepaidAmount <= ConfirmedPaidAmount);

ALTER TABLE dbo.SalesReturn
    ADD COLUMN RefundKey uuid UNIQUE,
    ADD COLUMN RefundedAmount numeric(18,4) NOT NULL DEFAULT 0 CHECK (RefundedAmount >= 0),
    ADD COLUMN RefundedOnUtc timestamptz;

CREATE TABLE dbo.AccountsReceivable(
    ReceivableKey uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    SourceType varchar(30) NOT NULL CHECK (SourceType = 'SalesOrder'),
    SourceId uuid NOT NULL,
    ShopOrderId bigint NOT NULL UNIQUE REFERENCES dbo.ShopOrder(Id),
    Amount numeric(18,4) NOT NULL CHECK (Amount > 0),
    RefundedAmount numeric(18,4) NOT NULL DEFAULT 0 CHECK (RefundedAmount >= 0),
    SettledAmount numeric(18,4) NOT NULL CHECK (SettledAmount >= 0),
    DueDate date NOT NULL,
    Status smallint NOT NULL CHECK (Status IN (0,1)),
    UNIQUE(SourceType,SourceId),
    CHECK (RefundedAmount + SettledAmount <= Amount)
);

CREATE TABLE dbo.ShopRefund(
    RefundKey uuid PRIMARY KEY,
    ShopOrderId bigint NOT NULL REFERENCES dbo.ShopOrder(Id),
    SalesReturnId bigint REFERENCES dbo.SalesReturn(Id),
    Amount numeric(18,4) NOT NULL CHECK (Amount > 0),
    ReceivableAmount numeric(18,4) NOT NULL CHECK (ReceivableAmount >= 0),
    PrepaidAmount numeric(18,4) NOT NULL CHECK (PrepaidAmount >= 0),
    FundTransactionId bigint NOT NULL UNIQUE REFERENCES dbo.FundTransaction(Id),
    OccurredOnUtc timestamptz NOT NULL,
    CHECK (Amount = ReceivableAmount + PrepaidAmount)
);
CREATE INDEX IX_ShopRefund_Order ON dbo.ShopRefund(ShopOrderId,OccurredOnUtc,RefundKey);
