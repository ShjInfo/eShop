ALTER TABLE dbo.DocumentServiceRequest DROP CONSTRAINT documentservicerequest_category_check;
ALTER TABLE dbo.DocumentServiceRequest ADD CONSTRAINT CK_DocumentServiceRequest_Category
    CHECK (Category IN ('S08','S09','S10'));

ALTER TABLE dbo.DocumentServiceQuoteLine DROP CONSTRAINT documentservicequoteline_kind_check;
ALTER TABLE dbo.DocumentServiceQuoteLine ADD CONSTRAINT CK_DocumentServiceQuoteLine_Kind
    CHECK (Kind IN ('RiskChecklist','WrittenOpinion','Translation','Glossary','Proofread','MaterialIndex','OrganizationSummary'));

CREATE TABLE dbo.DocumentServiceRevisionRequest (
    RevisionKey uuid PRIMARY KEY,
    LineKey uuid NOT NULL,
    DeliveryKey uuid NOT NULL,
    NoteData bytea NOT NULL,
    Digest text NOT NULL,
    RequestedBy uuid NOT NULL,
    RequestedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    FOREIGN KEY(LineKey,DeliveryKey) REFERENCES dbo.DocumentServiceDelivery(LineKey,DeliveryKey),
    UNIQUE(LineKey,DeliveryKey)
);
