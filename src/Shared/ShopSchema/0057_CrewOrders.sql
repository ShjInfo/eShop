CREATE TABLE dbo.CrewQuote (
    QuoteId uuid PRIMARY KEY,
    Category text NOT NULL CHECK (Category IN ('S05','S06')),
    Buyer uuid NOT NULL,
    Scope text NOT NULL,
    StartsAt timestamptz NOT NULL,
    MinutesPerWorker int NOT NULL CHECK (MinutesPerWorker BETWEEN 30 AND 480),
    HourlyRate numeric(18,2) NOT NULL CHECK (HourlyRate BETWEEN 1 AND 10000),
    WorkerA uuid NOT NULL,
    WorkerB uuid NOT NULL,
    WorkerCharge numeric(18,2) GENERATED ALWAYS AS (round(HourlyRate*MinutesPerWorker/60,2)) STORED,
    CHECK (WorkerA<>WorkerB AND Buyer<>WorkerA AND Buyer<>WorkerB)
);

CREATE TABLE dbo.CrewOrder (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    QuoteId uuid NOT NULL UNIQUE REFERENCES dbo.CrewQuote(QuoteId),
    State text NOT NULL DEFAULT 'Booked' CHECK (State IN ('Booked','Settled','RefundPending','Refunded')),
    ExtraKey uuid UNIQUE,
    ExtraWorker uuid,
    ExtraMinutes int CHECK (ExtraMinutes BETWEEN 1 AND 180),
    ExtraReason text,
    ExtraOrderId bigint UNIQUE REFERENCES dbo.ShopOrder(Id),
    CHECK ((ExtraKey IS NULL AND ExtraWorker IS NULL AND ExtraMinutes IS NULL AND ExtraReason IS NULL)
        OR (ExtraKey IS NOT NULL AND ExtraWorker IS NOT NULL AND ExtraMinutes IS NOT NULL AND ExtraReason IS NOT NULL)),
    CHECK (ExtraOrderId IS NULL OR (ExtraKey IS NOT NULL AND ExtraOrderId<>OrderId))
);

CREATE TABLE dbo.CrewAssignment (
    OrderId bigint NOT NULL REFERENCES dbo.CrewOrder(OrderId),
    Worker uuid NOT NULL,
    ItemKey uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    ReportKey uuid UNIQUE,
    Minutes int CHECK (Minutes BETWEEN 0 AND 480),
    ExtraWorked int CHECK (ExtraWorked BETWEEN 0 AND 180),
    ReportedBy uuid,
    ReportedAt timestamptz,
    Note text,
    ConfirmedAt timestamptz,
    SettledMinutes int CHECK (SettledMinutes BETWEEN 0 AND 480),
    SettledExtra int CHECK (SettledExtra BETWEEN 0 AND 180),
    CHECK (ConfirmedAt IS NULL OR ReportKey IS NOT NULL),
    PRIMARY KEY(OrderId,Worker)
);
CREATE INDEX IX_CrewAssignment_Worker ON dbo.CrewAssignment(Worker,OrderId);

CREATE TABLE dbo.CrewRefund (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    BookingOrderId bigint NOT NULL REFERENCES dbo.CrewOrder(OrderId),
    DisputeId uuid,
    RefundKey uuid NOT NULL UNIQUE,
    Amount numeric(18,2) NOT NULL CHECK (Amount>0),
    RequestedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    NextAttempt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AppliedAt timestamptz
);
CREATE INDEX IX_CrewRefund_Dispute ON dbo.CrewRefund(DisputeId);
CREATE INDEX IX_CrewRefund_Booking ON dbo.CrewRefund(BookingOrderId);
CREATE INDEX IX_CrewRefund_Next ON dbo.CrewRefund(NextAttempt) WHERE AppliedAt IS NULL;
