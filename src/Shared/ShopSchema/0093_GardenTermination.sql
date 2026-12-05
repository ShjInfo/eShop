ALTER TABLE dbo.OccasionOrderLine
    ADD COLUMN GardenReleasedAt timestamptz,
    ADD CONSTRAINT CK_OccasionOrderLine_GardenReleased CHECK (
        GardenReleasedAt IS NULL OR (ProofKey IS NULL AND AcceptedAt IS NULL AND GardenReleasedAt<StartsAt));

CREATE TABLE dbo.OccasionGardenTermination (
    AgreementKey uuid PRIMARY KEY,
    OrderId bigint NOT NULL REFERENCES dbo.OccasionOrder(OrderId),
    Reason text NOT NULL,
    ProposedBy uuid NOT NULL,
    ProposedAt timestamptz NOT NULL,
    Plan jsonb NOT NULL,
    RefundAmount numeric(18,2) NOT NULL CHECK (RefundAmount>0),
    Status text NOT NULL DEFAULT 'Pending' CHECK (Status IN ('Pending','Accepted','Declined','Superseded')),
    DecidedBy uuid,
    DecidedAt timestamptz,
    CHECK ((Status='Pending')=(DecidedAt IS NULL)),
    CHECK ((DecidedAt IS NULL)=(DecidedBy IS NULL)),
    CHECK (DecidedAt IS NULL OR DecidedAt>=ProposedAt),
    CHECK (Status NOT IN ('Accepted','Declined') OR ProposedBy<>DecidedBy)
);

CREATE UNIQUE INDEX UX_OccasionGardenTermination_Current
    ON dbo.OccasionGardenTermination(OrderId) WHERE Status IN ('Pending','Accepted');
