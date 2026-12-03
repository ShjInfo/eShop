CREATE TABLE dbo.EventSession (
    SessionKey uuid PRIMARY KEY,
    Category text NOT NULL CHECK (Category IN ('S13','S14')),
    Title text NOT NULL,
    Location text NOT NULL,
    StartsAt timestamptz NOT NULL,
    EndsAt timestamptz NOT NULL,
    Capacity integer NOT NULL CHECK (Capacity BETWEEN 1 AND 10000),
    SeatPrice numeric(18,2) NOT NULL CHECK (SeatPrice>=0),
    PublishedBy uuid NOT NULL,
    CancelledAt timestamptz,
    CancelReason text,
    CHECK (Category<>'S13' OR SeatPrice>0),
    CHECK (EndsAt>StartsAt)
);

CREATE TABLE dbo.EventRegistration (
    RegistrationKey uuid PRIMARY KEY,
    SessionKey uuid NOT NULL REFERENCES dbo.EventSession(SessionKey),
    Buyer uuid NOT NULL,
    OrderId bigint UNIQUE REFERENCES dbo.ShopOrder(Id),
    RequestHash bytea NOT NULL,
    State text NOT NULL DEFAULT 'Open' CHECK (State IN ('Open','Complete','Cancelled','RefundPending')),
    RegisteredAt timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE INDEX IX_EventRegistration_Session ON dbo.EventRegistration(SessionKey);

CREATE TABLE dbo.EventSeat (
    RegistrationKey uuid NOT NULL REFERENCES dbo.EventRegistration(RegistrationKey),
    SeatNumber integer NOT NULL CHECK (SeatNumber>0),
    SeatKey uuid NOT NULL UNIQUE,
    AdmissionCode uuid NOT NULL UNIQUE,
    AttendeeLabel text NOT NULL,
    CheckedInAt timestamptz,
    CheckedInBy uuid,
    PRIMARY KEY(RegistrationKey,SeatNumber),
    CHECK ((CheckedInAt IS NULL)=(CheckedInBy IS NULL))
);

CREATE TABLE dbo.EventRegistrationRefund (
    OrderId bigint PRIMARY KEY REFERENCES dbo.EventRegistration(OrderId),
    DisputeId uuid UNIQUE,
    RefundKey uuid NOT NULL UNIQUE,
    Amount numeric(18,2) NOT NULL CHECK (Amount>0),
    RequestedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    NextAttempt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AppliedAt timestamptz
);
CREATE INDEX IX_EventRegistrationRefund_Pending ON dbo.EventRegistrationRefund(NextAttempt) WHERE AppliedAt IS NULL;
