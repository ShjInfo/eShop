CREATE TABLE dbo.OccasionDumplingHandoff (
    OrderId bigint PRIMARY KEY REFERENCES dbo.OccasionHotDish(OrderId),
    OrderedPieces int NOT NULL CHECK (OrderedPieces>0),
    OfferedPieces int CHECK (OfferedPieces BETWEEN 1 AND OrderedPieces),
    OrderedServing text NOT NULL CHECK (OrderedServing IN ('热食','常温','冷食')),
    ActualServing text CHECK (ActualServing IN ('热食','常温','冷食')),
    CHECK ((OfferedPieces IS NULL)=(ActualServing IS NULL))
);
