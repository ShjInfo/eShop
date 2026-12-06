BEGIN;

WITH p AS (
    INSERT INTO dbo.product (
        productkey, sourcetemplatekey, sourcetemplateversion, sku, gtin, name,
        shortdescription, fulldescription, catalogtypeid, catalogtypename,
        catalogbrandid, catalogbrandname, tags, price, oldprice, cost,
        stockquantity, trackinventory, published, deleted, createdonutc, updatedonutc,
        rowversion, variantconfiguration, isperishable, shelflifedays,
        expirywarningdays, expirycriticaldays, purchaseunit, purchasetaxrate,
        priceincludestax, defaultwarehouseid)
    VALUES (
        gen_random_uuid(), NULL, NULL, 'PILOT-G01-001', NULL, 'G01 抽纸一提（Pilot R1）',
        'Pilot R1 固定价家清纸品', '受控试点用合成商品，不属于正式商品。',
        1, '家清纸品', 1, 'PilotBrand', ARRAY[]::text[], 9.90, NULL, 4.50,
        100, true, true, false, now(), now(),
        0, NULL, false, NULL, 0, 0, '提', 0, true, 1)
    RETURNING id
)
INSERT INTO dbo.inventorybalance (
    productid, warehouseid, quantityonhand, quantityreserved,
    inventoryamount, averagecost, lastcost, reorderpoint, updatedonutc)
SELECT id, 1, 100, 0, 450, 4.50, 4.50, 0, now() FROM p;

COMMIT;

SELECT id, name, price, stockquantity, published FROM dbo.product WHERE sku = 'PILOT-G01-001';
