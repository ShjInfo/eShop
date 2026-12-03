CREATE TABLE dbo.OccasionQuote (
    QuoteKey uuid PRIMARY KEY,
    Category text NOT NULL CHECK (Category IN ('S15','S16','S17','S18')),
    Buyer uuid NOT NULL,
    Title text NOT NULL,
    Location text NOT NULL,
    DueAt timestamptz NOT NULL,
    PublishedBy uuid NOT NULL,
    ApprovedAt timestamptz
);

CREATE TABLE dbo.OccasionQuoteLine (
    LineKey uuid PRIMARY KEY,
    QuoteKey uuid NOT NULL REFERENCES dbo.OccasionQuote(QuoteKey),
    Kind text NOT NULL,
    Terms text NOT NULL,
    Worker uuid NOT NULL,
    StartsAt timestamptz NOT NULL,
    EndsAt timestamptz NOT NULL,
    Units integer NOT NULL CHECK (Units BETWEEN 1 AND 5000),
    UnitPrice numeric(18,2) NOT NULL CHECK (UnitPrice>0),
    MaterialDisposition text CHECK (MaterialDisposition IN ('Transfer','Rental')),
    CHECK (EndsAt>StartsAt),
    CHECK ((Kind='Material')=(MaterialDisposition IS NOT NULL))
);
CREATE INDEX IX_OccasionQuoteLine_Quote ON dbo.OccasionQuoteLine(QuoteKey);

CREATE TABLE dbo.OccasionOrder (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    QuoteKey uuid NOT NULL UNIQUE REFERENCES dbo.OccasionQuote(QuoteKey),
    State text NOT NULL DEFAULT 'Open' CHECK (State IN ('Open','Complete','RefundPending'))
);

CREATE TABLE dbo.OccasionOrderLine (
    OrderItemId bigint PRIMARY KEY REFERENCES dbo.ShopOrderItem(Id),
    OrderId bigint NOT NULL REFERENCES dbo.OccasionOrder(OrderId),
    LineKey uuid NOT NULL REFERENCES dbo.OccasionQuoteLine(LineKey),
    CurrentWorker uuid NOT NULL,
    CurrentTerms text NOT NULL,
    StartsAt timestamptz NOT NULL,
    EndsAt timestamptz NOT NULL,
    ProofKey uuid UNIQUE,
    UnitsDelivered integer CHECK (UnitsDelivered>0),
    Evidence text,
    ReportedBy uuid,
    RecordedAt timestamptz,
    AcceptedAt timestamptz,
    UNIQUE(OrderId,LineKey)
);
CREATE INDEX IX_OccasionOrderLine_Worker ON dbo.OccasionOrderLine(CurrentWorker,StartsAt,EndsAt);

CREATE TABLE dbo.OccasionSubstitution (
    ChangeKey uuid PRIMARY KEY,
    OrderItemId bigint NOT NULL REFERENCES dbo.OccasionOrderLine(OrderItemId),
    Worker uuid NOT NULL,
    Terms text NOT NULL,
    ProposedBy uuid NOT NULL,
    ProposedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    ResolvedAt timestamptz,
    Accepted boolean,
    CHECK ((ResolvedAt IS NULL)=(Accepted IS NULL))
);
CREATE UNIQUE INDEX IX_OccasionSubstitution_Pending ON dbo.OccasionSubstitution(OrderItemId) WHERE Accepted IS NULL;

CREATE TABLE dbo.OccasionRefund (
    OrderId bigint PRIMARY KEY REFERENCES dbo.OccasionOrder(OrderId),
    DisputeId uuid UNIQUE,
    RefundKey uuid NOT NULL UNIQUE,
    Amount numeric(18,2) NOT NULL CHECK (Amount>0),
    RequestedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    NextAttempt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AppliedAt timestamptz
);
CREATE INDEX IX_OccasionRefund_Pending ON dbo.OccasionRefund(NextAttempt) WHERE AppliedAt IS NULL;
