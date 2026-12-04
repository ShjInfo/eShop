ALTER TABLE dbo.OccasionQuote
    DROP CONSTRAINT occasionquote_category_check,
    ADD CONSTRAINT occasionquote_category_check CHECK (Category IN ('S15','S16','S17','S18','S19','S20','S21','S29','S30','S31','S32'));

CREATE TABLE dbo.OccasionCareAccess (
    QuoteKey uuid PRIMARY KEY REFERENCES dbo.OccasionQuote(QuoteKey),
    VisitAddress text NOT NULL,
    KeyHandoffReference uuid NOT NULL,
    CareInstructions text NOT NULL,
    HandoffInstructions text NOT NULL
);

ALTER TABLE dbo.OccasionOrderLine ADD COLUMN IncidentNote text;
