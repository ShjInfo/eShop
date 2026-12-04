CREATE TABLE dbo.OccasionNoodleHandoff (
    OrderId bigint PRIMARY KEY REFERENCES dbo.OccasionHotDish(OrderId),
    OrderedPackaging text NOT NULL CHECK (OrderedPackaging IN ('汤面同装','汤面分装','无汤')),
    ActualPackaging text CHECK (ActualPackaging IN ('汤面同装','汤面分装','无汤')),
    RefusedAt timestamptz,
    CHECK (RefusedAt IS NULL OR ActualPackaging IS NOT NULL AND ActualPackaging<>OrderedPackaging)
);
