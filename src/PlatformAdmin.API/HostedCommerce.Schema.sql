CREATE TABLE IF NOT EXISTS dbo.HostedCart (
    Subject varchar(200) PRIMARY KEY,
    Revision bigint NOT NULL DEFAULT 0 CHECK(Revision>=0)
);
CREATE TABLE IF NOT EXISTS dbo.HostedCartItem (
    Subject varchar(200) NOT NULL REFERENCES dbo.HostedCart(Subject),
    ProductId bigint NOT NULL,
    ProductKey uuid NOT NULL,
    Quantity integer NOT NULL CHECK(Quantity BETWEEN 1 AND 999),
    PRIMARY KEY(Subject,ProductId)
);
CREATE TABLE IF NOT EXISTS dbo.HostedCheckoutRequest (
    RequestId uuid PRIMARY KEY,
    Subject varchar(200) NOT NULL,
    RequestHash bytea NOT NULL,
    ShopOrderId bigint NOT NULL REFERENCES dbo.ShopOrder(Id),
    CreatedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
);
ALTER TABLE dbo.HostedCartItem ADD COLUMN IF NOT EXISTS SelectionKey varchar(64) NOT NULL DEFAULT '';
ALTER TABLE dbo.HostedCartItem ADD COLUMN IF NOT EXISTS AttributeValueIds uuid[] NOT NULL DEFAULT '{}';
DO $selection$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid='dbo.hostedcartitem'::regclass AND conname='pk_hostedcartitem_selection'
    ) THEN
        ALTER TABLE dbo.HostedCartItem DROP CONSTRAINT IF EXISTS hostedcartitem_pkey;
        ALTER TABLE dbo.HostedCartItem ADD CONSTRAINT pk_hostedcartitem_selection PRIMARY KEY(Subject,ProductId,SelectionKey);
    END IF;
END $selection$;
CREATE INDEX IF NOT EXISTS IX_HostedCheckoutRequest_Subject ON dbo.HostedCheckoutRequest(Subject,CreatedOnUtc DESC);
ALTER TABLE dbo.HostedCart ADD COLUMN IF NOT EXISTS CouponCode varchar(50);
ALTER TABLE dbo.HostedCheckoutRequest ADD COLUMN IF NOT EXISTS CouponCode varchar(50);
CREATE TABLE IF NOT EXISTS dbo.HostedCartBundle (
    Subject varchar(200) NOT NULL REFERENCES dbo.HostedCart(Subject),
    BundleId bigint NOT NULL,
    Quantity integer NOT NULL CHECK(Quantity BETWEEN 1 AND 999),
    PRIMARY KEY(Subject,BundleId)
);
CREATE TABLE IF NOT EXISTS dbo.HostedBundleReservation (
    ShopOrderId bigint NOT NULL REFERENCES dbo.ShopOrder(Id) ON DELETE CASCADE,
    ProductId bigint NOT NULL REFERENCES dbo.Product(Id),
    Quantity bigint NOT NULL CHECK(Quantity > 0),
    PRIMARY KEY(ShopOrderId,ProductId)
);
CREATE INDEX IF NOT EXISTS IX_HostedBundleReservation_Product ON dbo.HostedBundleReservation(ProductId);
CREATE TABLE IF NOT EXISTS dbo.HostedProductReview (
    ProductId bigint NOT NULL REFERENCES dbo.Product(Id),
    PersonId uuid NOT NULL,
    Comment varchar(2000) NOT NULL DEFAULT '',
    Rating integer CHECK(Rating BETWEEN 1 AND 5),
    UpdatedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY(ProductId,PersonId),
    CHECK(length(trim(Comment)) > 0 OR Rating IS NOT NULL)
);
CREATE INDEX IF NOT EXISTS IX_HostedProductReview_Updated ON dbo.HostedProductReview(UpdatedOnUtc DESC);
ALTER TABLE dbo.HostedProductReview
    ADD COLUMN IF NOT EXISTS ReviewId uuid NOT NULL DEFAULT gen_random_uuid(),
    ADD COLUMN IF NOT EXISTS Reply varchar(2000);
CREATE UNIQUE INDEX IF NOT EXISTS UX_HostedProductReview_ReviewId ON dbo.HostedProductReview(ReviewId);

CREATE TABLE IF NOT EXISTS dbo.HostedOrderDispute (
    Id uuid PRIMARY KEY,
    OrderId bigint NOT NULL REFERENCES dbo.ShopOrder(Id),
    Buyer uuid NOT NULL,
    Reason varchar(2000) NOT NULL,
    OpenedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    Decision varchar(2000),
    ReviewedBy uuid,
    ReviewedOnUtc timestamptz,
    ApprovedRefund numeric(18,2),
    RefundKey uuid UNIQUE REFERENCES dbo.ShopRefund(RefundKey),
    UNIQUE (OrderId),
    CHECK ((Decision IS NULL)=(ReviewedBy IS NULL) AND (Decision IS NULL)=(ReviewedOnUtc IS NULL)
        AND (Decision IS NULL)=(ApprovedRefund IS NULL)),
    CHECK (ReviewedBy IS NULL OR ReviewedBy<>Buyer),
    CHECK (ApprovedRefund IS NULL OR ApprovedRefund>=0),
    CHECK (RefundKey IS NULL OR ApprovedRefund>0)
);

CREATE TABLE IF NOT EXISTS dbo.HostedDisputeEvidence (
    DisputeId uuid NOT NULL REFERENCES dbo.HostedOrderDispute(Id),
    RequestId uuid NOT NULL,
    Actor uuid NOT NULL,
    Party varchar(12) NOT NULL CHECK (Party IN ('buyer','merchant')),
    Statement varchar(2000) NOT NULL,
    CreatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (DisputeId, Actor, RequestId)
);

ALTER TABLE dbo.HostedDisputeEvidence ADD COLUMN IF NOT EXISTS PhotoTransferKey uuid;
