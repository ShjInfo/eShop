CREATE TABLE dbo.ConsultationProvider (
    Worker uuid PRIMARY KEY,
    ApprovalKey uuid NOT NULL UNIQUE,
    EvidenceReference text NOT NULL,
    ApprovedUntil timestamptz NOT NULL,
    Active boolean NOT NULL,
    ReviewedBy uuid NOT NULL,
    ReviewedAt timestamptz NOT NULL DEFAULT clock_timestamp()
);

ALTER TABLE dbo.CrewQuote DROP CONSTRAINT crewquote_category_check;
ALTER TABLE dbo.CrewQuote ALTER COLUMN WorkerB DROP NOT NULL;
ALTER TABLE dbo.CrewQuote ALTER COLUMN Buyer DROP NOT NULL;
ALTER TABLE dbo.CrewQuote ADD COLUMN CancellationPolicy text;
ALTER TABLE dbo.CrewQuote ADD COLUMN ConsultationMode text;
ALTER TABLE dbo.CrewQuote ADD CONSTRAINT CK_CrewQuote_CategoryTerms CHECK (
    (Category IN ('S05','S06') AND Buyer IS NOT NULL AND WorkerB IS NOT NULL AND CancellationPolicy IS NULL AND ConsultationMode IS NULL)
    OR (Category='S07' AND Buyer IS NULL AND WorkerB IS NULL AND MinutesPerWorker=30
        AND CancellationPolicy IS NOT NULL AND CancellationPolicy='BeforeStartFullOtherwiseByMinutes'
        AND ConsultationMode IS NOT NULL AND ConsultationMode IN ('remote','onSite'))
);
ALTER TABLE dbo.CrewOrder ADD COLUMN CancelledAt timestamptz;
ALTER TABLE dbo.CrewOrder ADD COLUMN ProviderApprovalKey uuid;
