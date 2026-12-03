CREATE TABLE dbo.CourierOffer (
    OfferId uuid PRIMARY KEY,
    Name text NOT NULL,
    PickupAddress text NOT NULL,
    DropoffAddress text NOT NULL,
    RouteMeters integer NOT NULL,
    MaxMeters integer NOT NULL,
    Price numeric(18,2) NOT NULL CHECK (Price>0),
    PublishedBy uuid NOT NULL,
    PublishedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    WithdrawnOnUtc timestamptz,
    CHECK (RouteMeters>0 AND RouteMeters<=MaxMeters AND MaxMeters<=50000),
    CHECK (PickupAddress<>DropoffAddress)
);

CREATE TABLE dbo.CourierServiceOrder (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    OfferId uuid NOT NULL REFERENCES dbo.CourierOffer(OfferId),
    ParcelNote text NOT NULL,
    Rider uuid,
    State text NOT NULL DEFAULT 'Placed' CHECK (State IN ('Placed','Assigned','PickedUp','Returning','Returned','Delivered','CanceledBeforePickup','Refunded')),
    CodeDigest bytea,
    CodeExpiresOnUtc timestamptz,
    RefundKey uuid UNIQUE,
    NextRefundAttempt timestamptz,
    CHECK ((CodeDigest IS NULL)=(CodeExpiresOnUtc IS NULL)),
    CHECK ((RefundKey IS NULL)=(NextRefundAttempt IS NULL))
);
CREATE INDEX IX_CourierServiceOrder_Refund ON dbo.CourierServiceOrder(NextRefundAttempt)
    WHERE RefundKey IS NOT NULL AND State IN ('Returned','CanceledBeforePickup');

CREATE TABLE dbo.CourierServiceEvent (
    Id uuid PRIMARY KEY,
    OrderId bigint NOT NULL REFERENCES dbo.CourierServiceOrder(OrderId),
    State text NOT NULL CHECK (State IN ('Assigned','PickedUp','Returning','Returned','Delivered','CanceledBeforePickup')),
    Actor uuid NOT NULL,
    Evidence text,
    OccurredOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    UNIQUE (OrderId,State)
);
