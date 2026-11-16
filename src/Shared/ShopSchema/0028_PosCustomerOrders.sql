ALTER TABLE dbo.MemberPointAccount ADD COLUMN PersonId uuid;
CREATE UNIQUE INDEX UX_MemberPointAccount_Person ON dbo.MemberPointAccount(PersonId) WHERE PersonId IS NOT NULL;

ALTER TABLE dbo.ShopOrder ADD COLUMN PosCustomerEnabled boolean NOT NULL DEFAULT false,
    ADD COLUMN PosClaimToken uuid,
    ADD COLUMN PosClaimExpiresUtc timestamptz,
    ADD CONSTRAINT CK_ShopOrder_PosClaim CHECK (
        (NOT PosCustomerEnabled OR Channel='InStore')
        AND ((PosClaimToken IS NULL AND PosClaimExpiresUtc IS NULL)
            OR (PosCustomerEnabled AND PosClaimToken IS NOT NULL AND PosClaimExpiresUtc IS NOT NULL)));
CREATE UNIQUE INDEX UX_ShopOrder_PosClaim ON dbo.ShopOrder(PosClaimToken) WHERE PosClaimToken IS NOT NULL;
CREATE INDEX IX_ShopOrder_PosCustomer ON dbo.ShopOrder(GlobalPersonId,CreatedOnUtc DESC,ShopOrderKey DESC)
    WHERE PosCustomerEnabled AND GlobalPersonId IS NOT NULL;

CREATE TABLE dbo.PosClaimThrottle (
    PersonId uuid PRIMARY KEY,
    WindowStart timestamptz NOT NULL,
    Attempts integer NOT NULL CHECK (Attempts > 0)
);

-- Keep the existing commerce review store available in standalone shops as well.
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
