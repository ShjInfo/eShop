CREATE TABLE dbo.ShopBundlePriceTier (
    BundleId bigint NOT NULL REFERENCES dbo.ShopBundle(Id) ON DELETE CASCADE,
    MinimumQuantity integer NOT NULL CHECK (MinimumQuantity BETWEEN 2 AND 999),
    UnitPrice numeric(18,4) NOT NULL CHECK (UnitPrice>=0),
    PRIMARY KEY (BundleId,MinimumQuantity)
);

ALTER TABLE dbo.ShopOrderItem ADD COLUMN NetPaidAllocation numeric(18,2) CHECK (NetPaidAllocation>=0);

CREATE TABLE dbo.HostedReturnRefund (
    RefundKey uuid PRIMARY KEY,
    OrderId bigint NOT NULL UNIQUE REFERENCES dbo.ShopOrder(Id),
    ReturnId bigint NOT NULL UNIQUE REFERENCES dbo.SalesReturn(Id),
    DisputeId uuid NOT NULL UNIQUE,
    Amount numeric(18,2) NOT NULL CHECK (Amount>0),
    RequestedBy uuid NOT NULL,
    RequestedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    NextAttempt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AppliedOnUtc timestamptz
);
CREATE INDEX IX_HostedReturnRefund_Pending ON dbo.HostedReturnRefund (NextAttempt,OrderId) WHERE AppliedOnUtc IS NULL;

-- Preserve the historical valuation for orders without a checkout allocation snapshot.
CREATE OR REPLACE FUNCTION dbo.shop_gross_profit_events(p_order_id bigint DEFAULT NULL)
RETURNS TABLE(
    OrderId bigint, OrderItemId bigint, ProductKey uuid, ProductName text, IsBundle boolean,
    WarehouseId bigint, EventKind text, EventKey uuid, EventNumber text, EventItemId bigint,
    OriginDeliveryItemId bigint, OccurredOnUtc timestamptz, Quantity numeric, Revenue numeric, Cost numeric)
LANGUAGE sql STABLE AS $$
    WITH line_bases AS (
        SELECT i.*,o.Subtotal,o.DiscountAmount AS OrderDiscount,
               sum(i.LineTotal) OVER(PARTITION BY i.ShopOrderId) AS OrderLineTotal,
               sum(i.LineTotal) OVER(PARTITION BY i.ShopOrderId ORDER BY i.Id ROWS UNBOUNDED PRECEDING) AS LineEnd
        FROM dbo.ShopOrderItem i JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId
        WHERE (p_order_id IS NULL OR i.ShopOrderId=p_order_id) AND o.CurrencyCode='CNY'
          AND EXISTS(SELECT 1 FROM dbo.SalesDelivery d
                     WHERE d.ShopOrderId=o.Id AND d.Status=1 AND d.DeliveredOnUtc IS NOT NULL)
    ), line_nets AS (
        SELECT l.*,CASE WHEN NetPaidAllocation IS NULL THEN 4 ELSE 2 END AS Scale,
            COALESCE(NetPaidAllocation,LineTotal-COALESCE(
            round(remainder*LineEnd/NULLIF(OrderLineTotal,0),4)-
            round(remainder*(LineEnd-LineTotal)/NULLIF(OrderLineTotal,0),4),0)) AS LineNet
        FROM line_bases l
        CROSS JOIN LATERAL (SELECT least(OrderDiscount,greatest(0,OrderLineTotal-greatest(0,Subtotal-OrderDiscount))) AS remainder) coupon
    ), deliveries AS (
        SELECT d.DeliveryKey,d.DeliveryNumber,d.DeliveredOnUtc,d.WarehouseId,di.Id AS DeliveryItemId,
               di.Quantity AS EventQuantity,l.ShopOrderId,l.Id AS LineId,l.ProductKey,l.ProductName,l.IsBundle,
               l.Quantity AS OrderedQuantity,l.LineNet,l.Scale,
               sum(di.Quantity) OVER(PARTITION BY l.Id ORDER BY d.Id,di.Id ROWS UNBOUNDED PRECEDING) AS DeliveredEnd,
               costs.ComponentCount,
               CASE WHEN costs.AllKnown AND costs.ComponentAmount=di.CostAmount THEN di.CostAmount END AS DeliveryCost
        FROM line_nets l JOIN dbo.SalesDeliveryItem di ON di.ShopOrderItemId=l.Id
        JOIN dbo.SalesDelivery d ON d.Id=di.SalesDeliveryId AND d.ShopOrderId=l.ShopOrderId AND d.Status=1
        CROSS JOIN LATERAL (
            SELECT count(*) AS ComponentCount,bool_and(c.UnitCost>0) AS AllKnown,sum(c.CostAmount) AS ComponentAmount
            FROM dbo.SalesDeliveryLine c WHERE c.SalesDeliveryItemId=di.Id
        ) costs
        WHERE d.DeliveredOnUtc IS NOT NULL
    ), delivery_values AS (
        SELECT d.*,round(LineNet*DeliveredEnd/OrderedQuantity,Scale)
                   -round(LineNet*(DeliveredEnd-EventQuantity)/OrderedQuantity,Scale) AS DeliveryRevenue
        FROM deliveries d
    ), returns AS (
        SELECT r.ReturnKey,r.ReturnNumber,r.CreatedOnUtc,r.WarehouseId AS ReturnWarehouseId,ri.Id AS ReturnItemId,
               ri.Quantity AS ReturnQuantity,d.*,
               sum(ri.Quantity) OVER(PARTITION BY d.DeliveryItemId ORDER BY r.Id,ri.Id ROWS UNBOUNDED PRECEDING) AS ReturnedEnd,
               CASE WHEN d.DeliveryCost IS NOT NULL AND costs.AllMatched AND costs.ComponentCount=d.ComponentCount
                      AND costs.DistinctComponents=d.ComponentCount
                    THEN costs.ComponentAmount END AS ReturnCost
        FROM delivery_values d JOIN dbo.SalesReturnItem ri ON ri.SalesDeliveryItemId=d.DeliveryItemId AND ri.ShopOrderItemId=d.LineId
        JOIN dbo.SalesReturn r ON r.Id=ri.SalesReturnId AND r.ShopOrderId=d.ShopOrderId AND r.Status=1
        CROSS JOIN LATERAL (
            SELECT count(*) AS ComponentCount,count(DISTINCT c.SalesDeliveryLineId) AS DistinctComponents,
                   bool_and(origin.SalesDeliveryItemId=d.DeliveryItemId) AS AllMatched,sum(c.CostAmount) AS ComponentAmount
            FROM dbo.SalesReturnLine c JOIN dbo.SalesDeliveryLine origin ON origin.Id=c.SalesDeliveryLineId
            WHERE c.SalesReturnItemId=ri.Id
        ) costs
    )
    SELECT d.ShopOrderId,d.LineId,d.ProductKey,d.ProductName::text,d.IsBundle,d.WarehouseId,
           'Delivery',d.DeliveryKey,d.DeliveryNumber::text,d.DeliveryItemId,d.DeliveryItemId,d.DeliveredOnUtc,
           d.EventQuantity,d.DeliveryRevenue,d.DeliveryCost
    FROM delivery_values d
    UNION ALL
    SELECT r.ShopOrderId,r.LineId,r.ProductKey,r.ProductName::text,r.IsBundle,r.ReturnWarehouseId,
           'Return',r.ReturnKey,r.ReturnNumber::text,r.ReturnItemId,r.DeliveryItemId,r.CreatedOnUtc,-r.ReturnQuantity,
           CASE WHEN r.Scale=2 THEN
               round(r.LineNet*(r.DeliveredEnd-r.EventQuantity+r.ReturnedEnd-r.ReturnQuantity)/r.OrderedQuantity,2)
                 -round(r.LineNet*(r.DeliveredEnd-r.EventQuantity+r.ReturnedEnd)/r.OrderedQuantity,2)
           ELSE round(r.DeliveryRevenue*(r.ReturnedEnd-r.ReturnQuantity)/r.EventQuantity,r.Scale)
                 -round(r.DeliveryRevenue*r.ReturnedEnd/r.EventQuantity,r.Scale)
           END,-r.ReturnCost
    FROM returns r;
$$;
