CREATE TABLE dbo.StorePickupEntry (
    Id smallint PRIMARY KEY CHECK (Id=1),
    TokenHash bytea NOT NULL
);

CREATE TABLE dbo.StorePickup (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    Token text UNIQUE NOT NULL,
    ExpiresAt timestamptz,
    RefundKey uuid UNIQUE,
    RefundReason text CHECK (RefundReason IN ('canceled','expired')),
    NextRefundAttempt timestamptz,
    CompletedAt timestamptz,
    CompletedBy uuid,
    TerminalId bigint REFERENCES dbo.PosTerminal(Id),
    CHECK ((RefundKey IS NULL) = (RefundReason IS NULL)),
    CHECK (CompletedAt IS NULL OR (CompletedBy IS NOT NULL AND TerminalId IS NOT NULL AND RefundKey IS NULL))
);
CREATE INDEX IX_StorePickup_Expiry ON dbo.StorePickup (ExpiresAt, OrderId) WHERE CompletedAt IS NULL AND RefundKey IS NULL;
CREATE INDEX IX_StorePickup_Refund ON dbo.StorePickup (NextRefundAttempt, OrderId) WHERE RefundKey IS NOT NULL;
