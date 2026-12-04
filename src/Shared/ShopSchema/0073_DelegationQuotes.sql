ALTER TABLE dbo.OccasionQuote
    DROP CONSTRAINT occasionquote_category_check,
    DROP CONSTRAINT occasionquote_supplement_category_check,
    ADD CONSTRAINT occasionquote_category_check CHECK (Category IN ('S15','S16','S17','S18','S19','S20','S29','S30','S31','S32')),
    ADD CONSTRAINT occasionquote_supplement_category_check CHECK (ParentItemId IS NULL OR Category IN ('S19','S20','S29','S32')),
    ADD COLUMN IncludedWaitMinutes integer,
    ADD COLUMN WaitUnitPrice numeric(18,2),
    ADD CHECK (
        (Category='S20' AND ParentItemId IS NULL AND IncludedWaitMinutes IS NOT NULL AND IncludedWaitMinutes>=0 AND WaitUnitPrice IS NOT NULL AND WaitUnitPrice>=0)
        OR ((Category<>'S20' OR ParentItemId IS NOT NULL) AND IncludedWaitMinutes IS NULL AND WaitUnitPrice IS NULL)
    );

ALTER TABLE dbo.OccasionOrderLine ADD COLUMN ReceiptReference text;
