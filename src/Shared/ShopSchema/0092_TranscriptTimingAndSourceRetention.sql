ALTER TABLE dbo.DocumentServiceRequest
    ADD COLUMN AudioSeconds int,
    ADD COLUMN SourcePurgedAt timestamptz,
    ALTER COLUMN SourceData DROP NOT NULL;

UPDATE dbo.DocumentServiceRequest SET AudioSeconds=AudioMinutes*60 WHERE Category='S22';

ALTER TABLE dbo.DocumentServiceRequest
    DROP CONSTRAINT CK_DocumentServiceRequest_Transcript,
    ADD CONSTRAINT CK_DocumentServiceRequest_Transcript CHECK (
        Category='S22' AND DraftKey IS NOT NULL AND DraftRevision IS NOT NULL AND DraftRevision>0
            AND AudioSeconds IS NOT NULL AND AudioSeconds BETWEEN 1 AND 360
            AND AudioMinutes IS NOT DISTINCT FROM CASE WHEN AudioSeconds%60=0 THEN AudioSeconds/60 END
            AND TranscriptBatches IS NOT NULL AND TranscriptBatches BETWEEN 1 AND least(3,AudioSeconds)
            AND TranscriptUnitPrice IS NOT NULL AND TranscriptUnitPrice>0
        OR Category<>'S22' AND DraftKey IS NULL AND DraftRevision IS NULL AND AudioMinutes IS NULL AND AudioSeconds IS NULL
            AND TranscriptBatches IS NULL AND TranscriptUnitPrice IS NULL),
    ADD CONSTRAINT CK_DocumentServiceRequest_SourceRetention CHECK (
        SourceData IS NOT NULL AND SourcePurgedAt IS NULL
        OR Category='S22' AND SourceData IS NULL AND SourcePurgedAt IS NOT NULL AND SourcePurgedAt>=AccessUntil);

CREATE INDEX IX_TranscriptSourceExpiry ON dbo.DocumentServiceRequest(AccessUntil,RequestKey)
    WHERE Category='S22' AND SourcePurgedAt IS NULL;

ALTER TABLE dbo.DocumentServiceQuoteLine
    DROP CONSTRAINT CK_DocumentServiceQuoteLine_Pricing,
    ADD COLUMN SecondOffset int NOT NULL DEFAULT 0,
    ADD CONSTRAINT CK_DocumentServiceQuoteLine_Pricing CHECK (Pricing IN ('Fixed','ByCharacter','ByMinute','BySecond')
        AND (Pricing IN ('ByMinute','BySecond'))=(Kind IN ('Transcript1','Transcript2','Transcript3'))
        AND (Pricing='BySecond' AND Units<=360 AND SecondOffset BETWEEN 0 AND 360-Units
            OR Pricing<>'BySecond' AND SecondOffset=0));

-- Amount is generated from the two cumulative rounded totals so no extra cent is charged when a batch is split.
ALTER TABLE dbo.DocumentServiceQuoteLine
    DROP COLUMN Amount,
    ADD COLUMN Amount numeric(18,2) GENERATED ALWAYS AS (
        CASE WHEN Pricing='BySecond' THEN round(UnitPrice*(SecondOffset+Units)/60,2)-round(UnitPrice*SecondOffset/60,2)
            ELSE UnitPrice*Units END) STORED;
