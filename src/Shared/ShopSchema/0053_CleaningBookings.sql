CREATE TABLE dbo.CleaningOffer (
    OfferId uuid PRIMARY KEY,
    Name text NOT NULL,
    WorkScope text NOT NULL,
    AddressPrefix text NOT NULL,
    Worker uuid NOT NULL,
    StartsAt timestamptz NOT NULL,
    Price numeric(18,2) NOT NULL CHECK (Price>0),
    ExtraPrice numeric(18,2) NOT NULL CHECK (ExtraPrice>0),
    PublishedBy uuid NOT NULL
);
CREATE INDEX IX_CleaningOffer_Worker ON dbo.CleaningOffer(Worker,StartsAt);

CREATE TABLE dbo.CleaningBooking (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    OfferId uuid NOT NULL REFERENCES dbo.CleaningOffer(OfferId),
    Address text NOT NULL,
    State text NOT NULL DEFAULT 'Booked' CHECK (State IN ('Booked','Working','Reported','Delivered','RefundPending','Refunded')),
    StartedAt timestamptz,
    ReportKey uuid UNIQUE,
    FinishedAt timestamptz,
    ReportedMinutes integer CHECK (ReportedMinutes BETWEEN 1 AND 150),
    ReportNote text,
    AcceptedMinutes integer CHECK (AcceptedMinutes BETWEEN 0 AND 150),
    ExtraKey uuid UNIQUE,
    ExtraOfferedAt timestamptz,
    ExtraOrderId bigint UNIQUE REFERENCES dbo.ShopOrder(Id),
    CHECK (ExtraOrderId IS NULL OR (ExtraKey IS NOT NULL AND ExtraOrderId<>OrderId))
);
CREATE INDEX IX_CleaningBooking_Offer ON dbo.CleaningBooking(OfferId);

CREATE TABLE dbo.CleaningRefund (
    OrderId bigint PRIMARY KEY REFERENCES dbo.CleaningBooking(OrderId),
    DisputeId uuid NOT NULL UNIQUE,
    RefundKey uuid NOT NULL UNIQUE,
    Amount numeric(18,2) NOT NULL CHECK (Amount>0),
    RequestedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    NextAttempt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AppliedAt timestamptz
);
CREATE INDEX IX_CleaningRefund_Next ON dbo.CleaningRefund(NextAttempt) WHERE AppliedAt IS NULL;
