CREATE TABLE dbo.MemberPointAccount(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    MemberCode varchar(40) NOT NULL UNIQUE,
    Balance bigint NOT NULL DEFAULT 0
);
CREATE TABLE dbo.MemberPointTransaction(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    AccountId bigint NOT NULL REFERENCES dbo.MemberPointAccount(Id),
    ShopOrderId bigint NOT NULL REFERENCES dbo.ShopOrder(Id),
    EventKey uuid NOT NULL UNIQUE,
    Earned bigint NOT NULL,
    Redeemed bigint NOT NULL,
    Points bigint GENERATED ALWAYS AS (Earned-Redeemed) STORED,
    CHECK (Earned<>0 OR Redeemed<>0),
    CreatedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX IX_MemberPointTransaction_Order ON dbo.MemberPointTransaction(ShopOrderId);

CREATE TABLE dbo.PosCoupon(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    Code varchar(40) NOT NULL UNIQUE,
    Discount numeric(18,4) NOT NULL CHECK (Discount > 0),
    ExpiresOnUtc timestamptz NOT NULL
);
CREATE TABLE dbo.CouponRedemption(
    CouponId bigint PRIMARY KEY REFERENCES dbo.PosCoupon(Id),
    ShopOrderId bigint NOT NULL UNIQUE REFERENCES dbo.ShopOrder(Id),
    Discount numeric(18,4) NOT NULL CHECK (Discount > 0)
);
ALTER TABLE dbo.ShopOrder ADD COLUMN PosMemberId bigint REFERENCES dbo.MemberPointAccount(Id);
ALTER TABLE dbo.ShopOrder ADD COLUMN PosRedeemedPoints bigint NOT NULL DEFAULT 0 CHECK (PosRedeemedPoints>=0);
ALTER TABLE dbo.ShopOrder ADD CONSTRAINT CK_ShopOrder_PosMember CHECK (PosMemberId IS NULL OR Channel='InStore');
