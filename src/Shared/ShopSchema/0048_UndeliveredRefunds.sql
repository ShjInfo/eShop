CREATE TABLE dbo.UndeliveredRefund (
    RefundKey uuid PRIMARY KEY,
    OrderId bigint NOT NULL UNIQUE REFERENCES dbo.ShopOrder(Id),
    DisputeId uuid NOT NULL UNIQUE,
    Amount numeric(18,2) NOT NULL CHECK (Amount > 0),
    RequestedBy uuid NOT NULL,
    RequestedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    NextAttempt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AppliedOnUtc timestamptz
);

CREATE TABLE dbo.UndeliveredRefundItem (
    RefundKey uuid NOT NULL REFERENCES dbo.UndeliveredRefund(RefundKey),
    OrderItemId bigint NOT NULL REFERENCES dbo.ShopOrderItem(Id),
    Quantity numeric(18,4) NOT NULL CHECK (Quantity > 0 AND Quantity=trunc(Quantity)),
    PRIMARY KEY (RefundKey,OrderItemId)
);
CREATE INDEX IX_UndeliveredRefundItem_OrderItem ON dbo.UndeliveredRefundItem(OrderItemId);
CREATE INDEX IX_UndeliveredRefund_Pending ON dbo.UndeliveredRefund(NextAttempt,OrderId) WHERE AppliedOnUtc IS NULL;

CREATE VIEW dbo.UndeliveredRefundQuantity AS
SELECT h.OrderId,i.OrderItemId,i.Quantity,(h.AppliedOnUtc IS NOT NULL) AS Applied
FROM dbo.UndeliveredRefund h JOIN dbo.UndeliveredRefundItem i ON i.RefundKey=h.RefundKey;
