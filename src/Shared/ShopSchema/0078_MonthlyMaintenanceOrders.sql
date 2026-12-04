ALTER TABLE dbo.OccasionQuote
    DROP CONSTRAINT occasionquote_category_check,
    DROP CONSTRAINT occasionquote_supplement_category_check,
    ADD CONSTRAINT occasionquote_category_check CHECK (Category IN ('S15','S16','S17','S18','S19','S20','S21','S23','S24','S26','S29','S30','S31','S32')),
    ADD CONSTRAINT occasionquote_supplement_category_check CHECK (ParentItemId IS NULL OR Category IN ('S19','S20','S26','S29','S32'));
