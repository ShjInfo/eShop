CREATE TABLE dbo.MovingQuote (
    QuoteId uuid PRIMARY KEY,
    Buyer uuid NOT NULL,
    Name text NOT NULL,
    PickupAddress text NOT NULL,
    DropoffAddress text NOT NULL,
    Pieces integer NOT NULL CHECK (Pieces BETWEEN 1 AND 100),
    Flights integer NOT NULL CHECK (Flights BETWEEN 0 AND 30),
    Meters integer NOT NULL CHECK (Meters BETWEEN 1 AND 50000),
    PieceRate numeric(18,2) NOT NULL CHECK (PieceRate>0),
    FlightRate numeric(18,2) NOT NULL CHECK (FlightRate>=0),
    KilometerRate numeric(18,2) NOT NULL CHECK (KilometerRate>=0),
    Amount numeric(18,2) GENERATED ALWAYS AS
        (round(Pieces*(PieceRate+Flights*FlightRate)+Meters*KilometerRate/1000,2)) STORED,
    CreatedBy uuid NOT NULL,
    CreatedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    CHECK (PickupAddress<>DropoffAddress)
);

CREATE TABLE dbo.MovingBooking (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    QuoteId uuid NOT NULL UNIQUE REFERENCES dbo.MovingQuote(QuoteId),
    State text NOT NULL DEFAULT 'Booked' CHECK (State IN ('Booked','Working','Reported','Finished','RefundPending','Refunded')),
    ChangeKey uuid UNIQUE,
    ExtraPieces integer CHECK (ExtraPieces BETWEEN 1 AND 100),
    ChangeReason text,
    ChangeOrderId bigint UNIQUE REFERENCES dbo.ShopOrder(Id),
    ReportKey uuid UNIQUE,
    ReportedPieces integer CHECK (ReportedPieces BETWEEN 0 AND 100),
    ReportedExtra integer CHECK (ReportedExtra BETWEEN 0 AND 100),
    ReportNote text,
    AcceptedPieces integer CHECK (AcceptedPieces BETWEEN 0 AND 100),
    AcceptedExtra integer CHECK (AcceptedExtra BETWEEN 0 AND 100),
    CHECK ((ChangeKey IS NULL)=(ExtraPieces IS NULL)),
    CHECK (ChangeOrderId IS NULL OR (ChangeKey IS NOT NULL AND ChangeOrderId<>OrderId))
);

CREATE TABLE dbo.MovingRefund (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    BookingOrderId bigint NOT NULL REFERENCES dbo.MovingBooking(OrderId),
    DisputeId uuid NOT NULL,
    RefundKey uuid NOT NULL UNIQUE,
    Amount numeric(18,2) NOT NULL CHECK (Amount>0),
    RequestedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    NextAttempt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AppliedAt timestamptz
);
CREATE INDEX IX_MovingRefund_Dispute ON dbo.MovingRefund(DisputeId);
CREATE INDEX IX_MovingRefund_Next ON dbo.MovingRefund(NextAttempt) WHERE AppliedAt IS NULL;
