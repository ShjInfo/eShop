ALTER TABLE dbo.OccasionDumplingHandoff ADD COLUMN RefusedAt timestamptz,
    ADD CHECK (RefusedAt IS NULL OR ActualServing IS NOT NULL AND ActualServing<>OrderedServing);
