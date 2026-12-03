CREATE TABLE dbo.LocalProductTerms (
    ProductId bigint PRIMARY KEY REFERENCES dbo.Product(Id),
    Category text NOT NULL CHECK (Category IN ('G05','G06Part','G06Install','G07')),
    Specification text NOT NULL,
    WeightGrams integer,
    ShippingPrefix text,
    AvailableDate date,
    PartProductId bigint REFERENCES dbo.Product(Id),
    Revision uuid NOT NULL,
    CHECK ((Category='G07')=(WeightGrams IS NOT NULL)),
    CHECK ((Category='G05')=(ShippingPrefix IS NOT NULL AND AvailableDate IS NOT NULL)),
    CHECK ((Category='G06Install')=(PartProductId IS NOT NULL)),
    CHECK (WeightGrams IS NULL OR WeightGrams BETWEEN 1 AND 50000)
);

ALTER TABLE dbo.ShopOrderItem ADD COLUMN LocalTermsJson jsonb;

CREATE TABLE dbo.LocalFulfillmentConsent (
    Id uuid PRIMARY KEY,
    OrderItemId bigint NOT NULL REFERENCES dbo.ShopOrderItem(Id),
    Specification text NOT NULL,
    Reason text NOT NULL,
    ProposedBy uuid NOT NULL,
    ProposedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    Accepted boolean,
    RespondedBy uuid,
    RespondedOnUtc timestamptz
);
CREATE INDEX IX_LocalFulfillmentConsent_Item ON dbo.LocalFulfillmentConsent(OrderItemId,ProposedOnUtc DESC,Id DESC);

ALTER TABLE dbo.SalesDeliveryItem ADD COLUMN VerifiedSpecification text;
ALTER TABLE dbo.SalesDeliveryItem ADD COLUMN VerifiedWeightGrams integer;
ALTER TABLE dbo.SalesDeliveryItem ADD COLUMN LocalConsentId uuid REFERENCES dbo.LocalFulfillmentConsent(Id);
ALTER TABLE dbo.Warehouse ADD CONSTRAINT CK_Warehouse_AfterSalesHoldNotDefault
    CHECK (Code<>'AFTERSALE_HOLD' OR NOT IsDefault);
