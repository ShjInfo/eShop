ALTER TABLE dbo.ShopOrderItem ADD COLUMN GrossProfit numeric(18,4);

CREATE INDEX IX_SalesReturnLine_ReturnItem ON dbo.SalesReturnLine(SalesReturnItemId);

-- Event dates determine the report period. Compute cumulative allocations before applying any period or warehouse filter.
CREATE FUNCTION dbo.shop_gross_profit_events(p_order_id bigint DEFAULT NULL)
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
        SELECT l.*,LineTotal-COALESCE(
            round(remainder*LineEnd/NULLIF(OrderLineTotal,0),4)-
            round(remainder*(LineEnd-LineTotal)/NULLIF(OrderLineTotal,0),4),0) AS LineNet
        FROM line_bases l
        CROSS JOIN LATERAL (SELECT least(OrderDiscount,greatest(0,OrderLineTotal-greatest(0,Subtotal-OrderDiscount))) AS remainder) coupon
    ), deliveries AS (
        SELECT d.DeliveryKey,d.DeliveryNumber,d.DeliveredOnUtc,d.WarehouseId,di.Id AS DeliveryItemId,
               di.Quantity AS EventQuantity,l.ShopOrderId,l.Id AS LineId,l.ProductKey,l.ProductName,l.IsBundle,
               l.Quantity AS OrderedQuantity,l.LineNet,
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
        SELECT d.*,round(LineNet*DeliveredEnd/OrderedQuantity,4)
                   -round(LineNet*(DeliveredEnd-EventQuantity)/OrderedQuantity,4) AS DeliveryRevenue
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
           round(r.DeliveryRevenue*(r.ReturnedEnd-r.ReturnQuantity)/r.EventQuantity,4)
             -round(r.DeliveryRevenue*r.ReturnedEnd/r.EventQuantity,4),-r.ReturnCost
    FROM returns r;
$$;
