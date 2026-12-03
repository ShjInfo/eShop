CREATE TABLE dbo.UniquePhysicalGood (
    ProductId bigint PRIMARY KEY REFERENCES dbo.Product(Id),
    CategoryCode text NOT NULL CHECK (CategoryCode IN ('G02','G03')),
    UnitNumber text NOT NULL UNIQUE
);

CREATE TABLE dbo.UniquePhysicalGoodVersion (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    ProductId bigint NOT NULL REFERENCES dbo.UniquePhysicalGood(ProductId),
    Model text NOT NULL,
    ConditionNote text NOT NULL,
    Photo bytea NOT NULL CHECK (octet_length(Photo) BETWEEN 1 AND 1048576),
    PhotoType text NOT NULL CHECK (PhotoType IN ('image/jpeg','image/png')),
    CreatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    CreatedBy uuid NOT NULL
);
CREATE INDEX IX_UniquePhysicalGoodVersion_Product ON dbo.UniquePhysicalGoodVersion(ProductId,Id DESC);

ALTER TABLE dbo.ShopOrderItem ADD COLUMN PhysicalGoodVersionId bigint REFERENCES dbo.UniquePhysicalGoodVersion(Id);
CREATE INDEX IX_ShopOrderItem_PhysicalGoodVersion ON dbo.ShopOrderItem(PhysicalGoodVersionId)
    WHERE PhysicalGoodVersionId IS NOT NULL;
ALTER TABLE dbo.SalesDeliveryItem ADD COLUMN VerifiedUnitNumber text;
ALTER TABLE dbo.SalesReturnItem ADD COLUMN VerifiedUnitNumber text;
