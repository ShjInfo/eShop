ALTER TABLE dbo.OccasionQuote
    DROP CONSTRAINT occasionquote_category_check,
    ADD CONSTRAINT occasionquote_category_check CHECK (Category IN ('G08','G09','G10','G11','S15','S16','S17','S18','S19','S20','S21','S23','S24','S26','S27','S29','S30','S31','S32'));
