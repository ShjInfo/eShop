CREATE TABLE dbo.ReferralQuote (
    QuoteKey uuid PRIMARY KEY,
    Category text NOT NULL CHECK (Category IN ('S11','S12')),
    Buyer uuid NOT NULL,
    Counterparty uuid NOT NULL,
    Worker uuid NOT NULL,
    SubjectReference text NOT NULL,
    Scope text NOT NULL,
    BaseFee numeric(18,2) NOT NULL CHECK (BaseFee>0),
    ResultFee numeric(18,2) NOT NULL CHECK (ResultFee>0),
    BaseDueAt timestamptz NOT NULL,
    ResultUntil timestamptz NOT NULL CHECK (ResultUntil>=BaseDueAt),
    AuthorizedAt timestamptz,
    RevokedAt timestamptz,
    ApprovedAt timestamptz,
    PublishedBy uuid NOT NULL,
    PublishedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    CHECK (Buyer<>Counterparty AND Worker<>Buyer AND Worker<>Counterparty)
);

CREATE TABLE dbo.ReferralPayment (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    QuoteKey uuid NOT NULL REFERENCES dbo.ReferralQuote(QuoteKey),
    Kind text NOT NULL CHECK (Kind IN ('Base','Result')),
    State text NOT NULL DEFAULT 'Open' CHECK (State IN ('Open','Recognized','RefundPending','Refunded','Voided')),
    UNIQUE(QuoteKey,Kind)
);

CREATE TABLE dbo.ReferralBaseProof (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ReferralPayment(OrderId),
    ProofKey uuid NOT NULL UNIQUE,
    Statement text NOT NULL,
    RecordedBy uuid NOT NULL,
    RecordedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AcceptedAt timestamptz
);

CREATE TABLE dbo.ReferralEvidence (
    EvidenceKey uuid PRIMARY KEY,
    BaseOrderId bigint NOT NULL REFERENCES dbo.ReferralPayment(OrderId),
    Kind text NOT NULL CHECK (Kind IN ('Intent','ExecutedLease','ExecutedSupply')),
    Counterparty uuid NOT NULL,
    SubjectReference text NOT NULL,
    ContractReference text NOT NULL,
    ExecutedAt timestamptz NOT NULL,
    Digest text NOT NULL,
    Payload bytea NOT NULL,
    SubmittedBy uuid NOT NULL,
    SubmittedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    BuyerConfirmedAt timestamptz,
    CounterpartyConfirmedAt timestamptz,
    UNIQUE(BaseOrderId,Kind,Digest),
    UNIQUE(BaseOrderId,EvidenceKey)
);

CREATE TABLE dbo.ReferralEvidenceAccess (
    EvidenceKey uuid NOT NULL REFERENCES dbo.ReferralEvidence(EvidenceKey),
    Actor uuid NOT NULL,
    ReadAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY(EvidenceKey,Actor)
);

CREATE TABLE dbo.ReferralResultClaim (
    BaseOrderId bigint PRIMARY KEY REFERENCES dbo.ReferralPayment(OrderId),
    EvidenceKey uuid NOT NULL UNIQUE,
    LowParty uuid NOT NULL,
    HighParty uuid NOT NULL,
    ContractReference text NOT NULL,
    Digest text NOT NULL UNIQUE,
    ApprovedBy uuid NOT NULL,
    ApprovedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    FOREIGN KEY(BaseOrderId,EvidenceKey) REFERENCES dbo.ReferralEvidence(BaseOrderId,EvidenceKey),
    UNIQUE(LowParty,HighParty,ContractReference),
    CHECK (LowParty<>HighParty)
);

CREATE TABLE dbo.ReferralRefund (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ReferralPayment(OrderId),
    DisputeId uuid NOT NULL UNIQUE,
    RefundKey uuid NOT NULL UNIQUE,
    Amount numeric(18,2) NOT NULL CHECK (Amount>0),
    RequestedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    NextAttempt timestamptz NOT NULL DEFAULT clock_timestamp(),
    AppliedAt timestamptz
);
CREATE INDEX IX_ReferralRefund_Next ON dbo.ReferralRefund(NextAttempt) WHERE AppliedAt IS NULL;
