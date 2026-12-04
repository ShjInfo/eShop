ALTER TABLE dbo.OccasionHotDish ADD COLUMN ChangeLineKey uuid REFERENCES dbo.OccasionQuoteLine(LineKey);
