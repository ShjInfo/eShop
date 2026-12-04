ALTER TABLE dbo.DocumentServiceRequest
    DROP CONSTRAINT CK_DocumentServiceRequest_Category,
    ADD COLUMN DraftKey uuid REFERENCES dbo.ShopListingDraft(DraftKey),
    ADD COLUMN DraftRevision bigint,
    ADD COLUMN AudioMinutes int,
    ADD COLUMN TranscriptBatches int,
    ADD COLUMN TranscriptUnitPrice numeric(18,2),
    ADD CONSTRAINT CK_DocumentServiceRequest_Category CHECK (Category IN ('S08','S09','S10','S22')),
    ADD CONSTRAINT CK_DocumentServiceRequest_Transcript CHECK (
        Category='S22' AND DraftKey IS NOT NULL AND DraftRevision IS NOT NULL AND DraftRevision>0
            AND AudioMinutes IS NOT NULL AND AudioMinutes BETWEEN 1 AND 6 AND TranscriptBatches IS NOT NULL
            AND TranscriptBatches BETWEEN 1 AND least(3,AudioMinutes) AND TranscriptUnitPrice IS NOT NULL AND TranscriptUnitPrice>0
        OR Category<>'S22' AND DraftKey IS NULL AND DraftRevision IS NULL AND AudioMinutes IS NULL
            AND TranscriptBatches IS NULL AND TranscriptUnitPrice IS NULL);

ALTER TABLE dbo.DocumentServiceQuoteLine
    DROP CONSTRAINT CK_DocumentServiceQuoteLine_Kind,
    DROP CONSTRAINT documentservicequoteline_pricing_check,
    ADD CONSTRAINT CK_DocumentServiceQuoteLine_Kind CHECK (Kind IN ('RiskChecklist','WrittenOpinion','Translation','Glossary',
        'Proofread','MaterialIndex','OrganizationSummary','Transcript1','Transcript2','Transcript3')),
    ADD CONSTRAINT CK_DocumentServiceQuoteLine_Pricing CHECK (Pricing IN ('Fixed','ByCharacter','ByMinute')
        AND (Pricing='ByMinute')=(Kind IN ('Transcript1','Transcript2','Transcript3')));
