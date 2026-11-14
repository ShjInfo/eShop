ALTER TABLE dbo.Product
    ADD COLUMN PurchaseUnit varchar(20),
    ADD COLUMN PurchaseTaxRate numeric(5,4) NOT NULL DEFAULT 0,
    ADD COLUMN PriceIncludesTax boolean NOT NULL DEFAULT true,
    ADD COLUMN DefaultWarehouseId bigint REFERENCES dbo.Warehouse(Id),
    ADD CONSTRAINT CK_Product_PurchaseTax CHECK (PurchaseTaxRate BETWEEN 0 AND 1);

ALTER TABLE dbo.CatalogSupplierProduct
    ADD COLUMN SupplierSku varchar(80),
    ADD COLUMN PurchasePrice numeric(18,4),
    ADD COLUMN MinOrderQuantity numeric(18,4),
    ADD COLUMN LeadTimeDays int,
    ADD CONSTRAINT CK_SupplierProduct_Purchase CHECK (
        (PurchasePrice IS NULL OR PurchasePrice >= 0)
        AND (MinOrderQuantity IS NULL OR MinOrderQuantity > 0)
        AND (LeadTimeDays IS NULL OR LeadTimeDays BETWEEN 0 AND 3650));
