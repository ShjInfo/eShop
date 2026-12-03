CREATE TABLE dbo.DocumentServiceProvider (
    Worker uuid NOT NULL,
    Category text NOT NULL CHECK (Category='S08'),
    ApprovalKey uuid NOT NULL UNIQUE,
    EvidenceReference text NOT NULL,
    ApprovedUntil timestamptz NOT NULL,
    Active boolean NOT NULL,
    ReviewedBy uuid NOT NULL,
    PRIMARY KEY(Worker,Category)
);

CREATE TABLE dbo.DocumentServiceRequest (
    RequestKey uuid PRIMARY KEY,
    Category text NOT NULL CHECK (Category IN ('S08','S09')),
    Buyer uuid NOT NULL,
    Worker uuid NOT NULL CHECK (Worker<>Buyer),
    Scope text NOT NULL,
    SourceKey uuid NOT NULL UNIQUE,
    SourceData bytea NOT NULL,
    SourceDigest text NOT NULL,
    CharacterCount int NOT NULL CHECK (CharacterCount>=0),
    AccessUntil timestamptz NOT NULL,
    RevokedAt timestamptz,
    CreatedAt timestamptz NOT NULL DEFAULT clock_timestamp()
);

CREATE TABLE dbo.DocumentServiceQuote (
    QuoteKey uuid PRIMARY KEY,
    RequestKey uuid NOT NULL REFERENCES dbo.DocumentServiceRequest(RequestKey),
    Revision int NOT NULL CHECK (Revision>=1),
    DueAt timestamptz NOT NULL,
    ProviderApprovalKey uuid,
    ApprovedAt timestamptz,
    CreatedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    UNIQUE(RequestKey,Revision)
);
CREATE UNIQUE INDEX UX_DocumentServiceQuote_Approved ON dbo.DocumentServiceQuote(RequestKey) WHERE ApprovedAt IS NOT NULL;

CREATE TABLE dbo.DocumentServiceQuoteLine (
    LineKey uuid PRIMARY KEY,
    QuoteKey uuid NOT NULL REFERENCES dbo.DocumentServiceQuote(QuoteKey),
    Kind text NOT NULL CHECK (Kind IN ('RiskChecklist','WrittenOpinion','Translation','Glossary','Proofread')),
    Terms text NOT NULL,
    UnitPrice numeric(18,2) NOT NULL CHECK (UnitPrice>0),
    Units int NOT NULL CHECK (Units>0),
    Pricing text NOT NULL CHECK (Pricing IN ('Fixed','ByCharacter')),
    Amount numeric(18,2) GENERATED ALWAYS AS (UnitPrice*Units) STORED,
    RevisionLimit int NOT NULL CHECK (RevisionLimit BETWEEN 0 AND 3),
    UNIQUE(QuoteKey,Kind),
    UNIQUE(QuoteKey,LineKey),
    CHECK (Pricing<>'Fixed' OR Units=1)
);

CREATE TABLE dbo.DocumentServiceOrder (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    QuoteKey uuid NOT NULL UNIQUE REFERENCES dbo.DocumentServiceQuote(QuoteKey),
    State text NOT NULL DEFAULT 'InProgress' CHECK (State IN ('InProgress','Settled','RefundPending','Refunded'))
);

CREATE TABLE dbo.DocumentServiceDelivery (
    DeliveryKey uuid PRIMARY KEY,
    QuoteKey uuid NOT NULL,
    LineKey uuid NOT NULL,
    Version int NOT NULL CHECK (Version BETWEEN 1 AND 4),
    ContentData bytea NOT NULL,
    Digest text NOT NULL,
    DeliveredBy uuid NOT NULL,
    DeliveredAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    FOREIGN KEY(QuoteKey,LineKey) REFERENCES dbo.DocumentServiceQuoteLine(QuoteKey,LineKey),
    UNIQUE(LineKey,Version),
    UNIQUE(LineKey,DeliveryKey)
);

CREATE TABLE dbo.DocumentServiceLineState (
    LineKey uuid PRIMARY KEY REFERENCES dbo.DocumentServiceQuoteLine(LineKey),
    OrderId bigint NOT NULL REFERENCES dbo.DocumentServiceOrder(OrderId),
    CurrentKey uuid,
    AcceptedKey uuid,
    RevisionRequested boolean NOT NULL DEFAULT false,
    AcceptedAt timestamptz,
    FinalDisposition text CHECK (FinalDisposition IN ('Retained','Refunded')),
    FOREIGN KEY(LineKey,CurrentKey) REFERENCES dbo.DocumentServiceDelivery(LineKey,DeliveryKey),
    FOREIGN KEY(LineKey,AcceptedKey) REFERENCES dbo.DocumentServiceDelivery(LineKey,DeliveryKey),
    CHECK ((AcceptedKey IS NULL)=(AcceptedAt IS NULL)),
    CHECK (AcceptedKey IS NULL OR (CurrentKey IS NOT NULL AND AcceptedKey=CurrentKey AND NOT RevisionRequested))
);

CREATE TABLE dbo.DocumentServiceRefund (
    OrderId bigint PRIMARY KEY REFERENCES dbo.DocumentServiceOrder(OrderId),
    DisputeId uuid,
    RefundKey uuid NOT NULL UNIQUE,
    Amount numeric(18,2) NOT NULL CHECK (Amount>0),
    RequestedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    NextAttempt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AppliedAt timestamptz
);
CREATE INDEX IX_DocumentServiceRefund_Dispute ON dbo.DocumentServiceRefund(DisputeId);
CREATE INDEX IX_DocumentServiceRefund_Next ON dbo.DocumentServiceRefund(NextAttempt) WHERE AppliedAt IS NULL;
