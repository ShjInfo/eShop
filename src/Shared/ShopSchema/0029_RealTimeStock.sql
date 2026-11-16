ALTER TABLE dbo.ShopOrder ADD COLUMN StockPaymentDeadline timestamptz;
CREATE INDEX IX_ShopOrder_StockPaymentDue ON dbo.ShopOrder(StockPaymentDeadline,Id)
    WHERE StockPaymentDeadline IS NOT NULL AND OrderStatus=1 AND PaymentStatus=0;

CREATE TABLE dbo.OnlineStockPayment (
    PaymentKey uuid PRIMARY KEY,
    ShopOrderId bigint NOT NULL REFERENCES dbo.ShopOrder(Id),
    PaidAmount numeric(18,4) NOT NULL CHECK (PaidAmount > 0),
    PaidOnUtc timestamptz NOT NULL,
    Status text NOT NULL CHECK (Status IN ('Applied','RefundRequired'))
);
CREATE UNIQUE INDEX UX_OnlineStockPayment_Applied ON dbo.OnlineStockPayment(ShopOrderId) WHERE Status='Applied';

CREATE TABLE dbo.OnlineStockCommit (
    ReservationId bigint PRIMARY KEY REFERENCES dbo.InventoryReservation(Id),
    QuantityRemaining numeric(18,4) NOT NULL CHECK (QuantityRemaining >= 0),
    CostRemaining numeric(18,4) NOT NULL CHECK (CostRemaining >= 0),
    CHECK (QuantityRemaining > 0 OR CostRemaining = 0)
);

CREATE OR REPLACE FUNCTION dbo.inventory_reserve(
    p_shop_order_id bigint, p_shop_order_item_id bigint, p_product_id bigint,
    p_warehouse_id bigint, p_quantity numeric, p_expires_on_utc timestamptz
) RETURNS TABLE(reservation_id bigint, available_after numeric)
LANGUAGE plpgsql AS $$
DECLARE
    v_reservation dbo.InventoryReservation%ROWTYPE;
    v_available numeric;
BEGIN
    IF p_quantity IS NULL OR p_quantity <= 0 OR p_quantity >= 100000000000000 OR p_quantity <> trunc(p_quantity, 4) THEN
        RAISE EXCEPTION 'invalid_inventory_quantity' USING ERRCODE = '22023';
    END IF;
    PERFORM 1 FROM dbo.Product WHERE Id = p_product_id FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'product_not_found' USING ERRCODE = 'P0002';
    END IF;

    SELECT r.* INTO v_reservation FROM dbo.InventoryReservation r
        WHERE r.ShopOrderId = p_shop_order_id AND r.ProductId = p_product_id FOR UPDATE;
    IF FOUND THEN
        IF v_reservation.Status <> 0 THEN
            RAISE EXCEPTION 'invalid_state' USING ERRCODE = 'P0001';
        END IF;
        IF (v_reservation.Quantity, v_reservation.WarehouseId, v_reservation.ExpiresOnUtc)
            IS DISTINCT FROM (p_quantity, p_warehouse_id, p_expires_on_utc)
        THEN
            RAISE EXCEPTION 'duplicate_request' USING ERRCODE = 'P0001';
        END IF;
        SELECT COALESCE(v_reservation.AvailableAfter, b.QuantityAvailable) INTO STRICT v_available
        FROM dbo.InventoryBalance b WHERE b.ProductId = p_product_id AND b.WarehouseId = p_warehouse_id;
        RETURN QUERY SELECT v_reservation.Id, v_available;
        RETURN;
    END IF;

    UPDATE dbo.InventoryBalance b SET QuantityReserved = b.QuantityReserved + p_quantity,
        UpdatedOnUtc = CURRENT_TIMESTAMP
    WHERE b.ProductId = p_product_id AND b.WarehouseId = p_warehouse_id
      AND b.QuantityOnHand - b.QuantityReserved >= p_quantity
    RETURNING b.QuantityAvailable INTO v_available;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'insufficient_stock' USING ERRCODE = 'P0001';
    END IF;
    INSERT INTO dbo.InventoryReservation(ShopOrderId, ShopOrderItemId, ProductId, WarehouseId,
        Quantity, ExpiresOnUtc, AvailableAfter)
    VALUES (p_shop_order_id, p_shop_order_item_id, p_product_id, p_warehouse_id,
        p_quantity, p_expires_on_utc, v_available)
    RETURNING * INTO v_reservation;

    PERFORM dbo.sync_product_stock(p_product_id);
    RETURN QUERY SELECT v_reservation.Id, v_reservation.AvailableAfter;
END;
$$;

CREATE FUNCTION dbo.inventory_pos_sale(
    p_product bigint, p_warehouse bigint, p_quantity numeric,
    p_delivery uuid, p_line uuid, p_actor uuid
) RETURNS TABLE(cost_used numeric, amount numeric)
LANGUAGE plpgsql AS $$
DECLARE
    v_ledger dbo.InventoryLedger%ROWTYPE;
    v_key varchar := 'POS-delivery:' || p_line;
    v_cost numeric;
    v_after numeric;
BEGIN
    IF p_quantity IS NULL OR p_quantity <= 0 OR p_quantity >= 100000000000000
        OR p_quantity <> trunc(p_quantity,4) OR p_delivery IS NULL OR p_line IS NULL THEN
        RAISE EXCEPTION 'invalid_inventory_quantity' USING ERRCODE='22023';
    END IF;

    -- Use the same product-before-balance lock order as inventory_reserve and inventory_post.
    PERFORM 1 FROM dbo.Product WHERE Id=p_product FOR UPDATE;
    PERFORM pg_advisory_xact_lock(hashtextextended(v_key,751028907));
    SELECT * INTO v_ledger FROM dbo.InventoryLedger WHERE IdempotencyKey=v_key;
    IF FOUND THEN
        IF (v_ledger.ProductId,v_ledger.WarehouseId,v_ledger.Quantity,v_ledger.SourceId)
           IS DISTINCT FROM (p_product,p_warehouse,-p_quantity,p_delivery) THEN
            RAISE EXCEPTION 'duplicate_request' USING ERRCODE='P0001';
        END IF;
        RETURN QUERY SELECT v_ledger.UnitCost,v_ledger.Amount;
        RETURN;
    END IF;

    WITH eligible AS MATERIALIZED (
        SELECT -dbo.inventory_outflow_amount(InventoryAmount,QuantityOnHand,p_quantity) AS Cost
        FROM dbo.InventoryBalance
        WHERE ProductId=p_product AND WarehouseId=p_warehouse AND QuantityOnHand-QuantityReserved>=p_quantity
        FOR UPDATE
    )
    UPDATE dbo.InventoryBalance AS b SET QuantityOnHand=b.QuantityOnHand-p_quantity,
        InventoryAmount=b.InventoryAmount-e.Cost,
        AverageCost=CASE WHEN b.QuantityOnHand=p_quantity THEN 0
            ELSE round((b.InventoryAmount-e.Cost)/(b.QuantityOnHand-p_quantity),4) END,
        UpdatedOnUtc=CURRENT_TIMESTAMP
    FROM eligible e WHERE b.ProductId=p_product AND b.WarehouseId=p_warehouse
        AND b.QuantityOnHand-b.QuantityReserved>=p_quantity
    RETURNING b.QuantityOnHand,e.Cost INTO v_after,v_cost;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'insufficient_stock' USING ERRCODE='P0001';
    END IF;

    INSERT INTO dbo.InventoryLedger(ProductId,WarehouseId,Quantity,UnitCost,Amount,BalanceAfter,
        SourceType,SourceId,SourceLineId,IdempotencyKey,OperatorId)
    VALUES(p_product,p_warehouse,-p_quantity,round(v_cost/p_quantity,4),-v_cost,v_after,
        'SalesDelivery',p_delivery,p_line,v_key,p_actor) RETURNING * INTO v_ledger;
    PERFORM dbo.sync_product_stock(p_product);
    RETURN QUERY SELECT v_ledger.UnitCost,v_ledger.Amount;
END;
$$;
