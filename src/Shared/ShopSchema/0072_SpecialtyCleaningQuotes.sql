ALTER TABLE dbo.OccasionQuote DROP CONSTRAINT occasionquote_category_check;
ALTER TABLE dbo.OccasionQuote
    ADD CONSTRAINT occasionquote_category_check CHECK (Category IN ('S15','S16','S17','S18','S19','S29','S30','S31','S32'));
ALTER TABLE dbo.OccasionQuote DROP CONSTRAINT occasionquote_check1;
ALTER TABLE dbo.OccasionQuote
    ADD CONSTRAINT occasionquote_supplement_category_check CHECK (ParentItemId IS NULL OR Category IN ('S19','S29','S32'));
