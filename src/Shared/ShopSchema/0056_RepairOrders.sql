CREATE TABLE dbo.RepairQuote (
    QuoteId uuid PRIMARY KEY,
    Buyer uuid NOT NULL,
    Address text NOT NULL,
    WorkScope text NOT NULL,
    VisitFee numeric(18,2) NOT NULL CHECK (VisitFee>0),
    LaborRate numeric(18,2) NOT NULL CHECK (LaborRate>0),
    LaborMinutes int NOT NULL CHECK (LaborMinutes BETWEEN 1 AND 480),
    PartName text NOT NULL,
    PartPrice numeric(18,2) NOT NULL CHECK (PartPrice>0),
    PartCount int NOT NULL CHECK (PartCount BETWEEN 0 AND 100),
    Total numeric(18,2) GENERATED ALWAYS AS (VisitFee+LaborRate*LaborMinutes+PartPrice*PartCount) STORED
);

CREATE TABLE dbo.RepairOrder (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    QuoteId uuid NOT NULL UNIQUE REFERENCES dbo.RepairQuote(QuoteId),
    VisitItemKey uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    LaborItemKey uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    PartItemKey uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    State text NOT NULL DEFAULT 'Booked' CHECK (State IN ('Booked','Working','Reported','Finished','RefundPending','Refunded')),
    ChangeId uuid UNIQUE,
    ChangeParts int CHECK (ChangeParts BETWEEN 1 AND 100),
    ChangeNote text,
    ChangeOrderId bigint UNIQUE REFERENCES dbo.ShopOrder(Id),
    ReportId uuid UNIQUE,
    Report jsonb,
    Accepted jsonb,
    CHECK ((ChangeId IS NULL)=(ChangeParts IS NULL)),
    CHECK (ChangeOrderId IS NULL OR (ChangeId IS NOT NULL AND ChangeOrderId<>OrderId))
);

CREATE TABLE dbo.RepairRefund (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    BookingOrderId bigint NOT NULL REFERENCES dbo.RepairOrder(OrderId),
    DisputeId uuid NOT NULL,
    RefundKey uuid NOT NULL UNIQUE,
    Amount numeric(18,2) NOT NULL CHECK (Amount>0),
    RequestedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    NextAttempt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AppliedAt timestamptz
);
CREATE INDEX IX_RepairRefund_Dispute ON dbo.RepairRefund(DisputeId);
CREATE INDEX IX_RepairRefund_Next ON dbo.RepairRefund(NextAttempt) WHERE AppliedAt IS NULL;
