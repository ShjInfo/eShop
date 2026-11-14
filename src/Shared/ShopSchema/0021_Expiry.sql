ALTER TABLE dbo.Product ADD COLUMN IsPerishable boolean NOT NULL DEFAULT false,
    ADD COLUMN ShelfLifeDays int,
    ADD COLUMN ExpiryWarningDays int NOT NULL DEFAULT 30,
    ADD COLUMN ExpiryCriticalDays int NOT NULL DEFAULT 7,
    ADD CONSTRAINT CK_Product_ShelfLife CHECK (ShelfLifeDays BETWEEN 1 AND 3650),
    ADD CONSTRAINT CK_Product_ExpiryDays CHECK (ExpiryWarningDays BETWEEN 0 AND 3650
        AND ExpiryCriticalDays BETWEEN 0 AND ExpiryWarningDays);

ALTER TABLE dbo.GoodsReceiptLine ADD COLUMN ShelfLifeDays int,
    ADD CONSTRAINT CK_GoodsReceiptLine_ShelfLife CHECK (ShelfLifeDays BETWEEN 1 AND 3650);

CREATE INDEX IX_GoodsReceiptLine_Expiry ON dbo.GoodsReceiptLine(ExpiryDate)
    WHERE ExpiryDate IS NOT NULL;
