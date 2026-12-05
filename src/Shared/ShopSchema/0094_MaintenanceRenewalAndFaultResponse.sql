CREATE TABLE dbo.OccasionMaintenanceTerms (
    QuoteKey uuid PRIMARY KEY REFERENCES dbo.OccasionQuote(QuoteKey),
    PeriodStart timestamptz NOT NULL,
    ResponseHours int NOT NULL CHECK (ResponseHours>0),
    PreviousOrderId bigint REFERENCES dbo.OccasionOrder(OrderId)
);
CREATE INDEX IX_OccasionMaintenanceTerms_PreviousOrder ON dbo.OccasionMaintenanceTerms(PreviousOrderId)
    WHERE PreviousOrderId IS NOT NULL;

CREATE TABLE dbo.OccasionMaintenanceFault (
    FaultKey uuid PRIMARY KEY,
    OrderId bigint NOT NULL REFERENCES dbo.OccasionOrder(OrderId),
    ReportedBy uuid NOT NULL,
    Equipment text NOT NULL,
    Description text NOT NULL,
    OpenedAt timestamptz NOT NULL,
    DueAt timestamptz NOT NULL,
    RespondedBy uuid,
    RespondedAt timestamptz,
    Response text,
    ResponseKind text CHECK (ResponseKind IN ('RemoteGuidance','Dispatch')),
    ScheduledVisitAt timestamptz,
    OverdueRecordedAt timestamptz,
    CHECK (DueAt>OpenedAt),
    CHECK ((RespondedAt IS NULL)=(RespondedBy IS NULL) AND (RespondedAt IS NULL)=(Response IS NULL)
        AND (RespondedAt IS NULL)=(ResponseKind IS NULL)),
    CHECK ((ResponseKind IS NOT DISTINCT FROM 'Dispatch')=(ScheduledVisitAt IS NOT NULL)),
    CHECK (ScheduledVisitAt IS NULL OR ScheduledVisitAt>=RespondedAt),
    CHECK (RespondedAt IS NULL OR RespondedAt>=OpenedAt),
    CHECK (OverdueRecordedAt IS NULL OR OverdueRecordedAt>DueAt),
    CHECK (RespondedAt IS NULL OR (RespondedAt>DueAt)=(OverdueRecordedAt IS NOT NULL))
);
CREATE INDEX IX_OccasionMaintenanceFault_OpenDeadline ON dbo.OccasionMaintenanceFault(DueAt,FaultKey)
    WHERE RespondedAt IS NULL AND OverdueRecordedAt IS NULL;
