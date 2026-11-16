CREATE TABLE dbo.ShopCouponClaimRule(
    CouponId bigint PRIMARY KEY REFERENCES dbo.ShopCoupon(Id),
    AllowedShopId integer CHECK (AllowedShopId>0),
    ProductIds bigint[] NOT NULL DEFAULT '{}',
    CategoryIds integer[] NOT NULL DEFAULT '{}',
    MinimumAmount numeric(18,4) NOT NULL DEFAULT 0 CHECK (MinimumAmount>=0),
    MinimumUnits integer NOT NULL DEFAULT 1 CHECK (MinimumUnits>0),
    ClaimLimit integer NOT NULL DEFAULT 1 CHECK (ClaimLimit BETWEEN 1 AND 100),
    StartsOnUtc timestamptz NOT NULL,
    ExpiresOnUtc timestamptz NOT NULL,
    CHECK (ExpiresOnUtc>StartsOnUtc)
);
CREATE TABLE dbo.ShopCouponGrant(
    GrantKey uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    RequestKey uuid NOT NULL,
    CouponId bigint NOT NULL REFERENCES dbo.ShopCouponClaimRule(CouponId),
    PersonId uuid NOT NULL,
    ShopId integer NOT NULL CHECK (ShopId>0),
    GrantedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UsedOrderId bigint UNIQUE REFERENCES dbo.ShopOrder(Id),
    UNIQUE(PersonId,RequestKey)
);
CREATE INDEX IX_ShopCouponGrant_Limit ON dbo.ShopCouponGrant(CouponId,PersonId);
CREATE TABLE dbo.ShopCouponGrantUse(
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    GrantKey uuid NOT NULL REFERENCES dbo.ShopCouponGrant(GrantKey),
    Discount numeric(18,4) NOT NULL CHECK (Discount>0),
    UsedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    RestoredOnUtc timestamptz
);
