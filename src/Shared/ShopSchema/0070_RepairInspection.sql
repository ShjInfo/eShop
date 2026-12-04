ALTER TABLE dbo.RepairQuote ADD COLUMN InspectionDraftKey uuid REFERENCES dbo.ShopListingDraft(DraftKey);
ALTER TABLE dbo.RepairQuote DROP CONSTRAINT repairquote_laborminutes_check;
ALTER TABLE dbo.RepairQuote ADD CHECK (
    (InspectionDraftKey IS NULL AND LaborMinutes BETWEEN 1 AND 480)
    OR (InspectionDraftKey IS NOT NULL AND LaborMinutes=0 AND PartCount=0));

ALTER TABLE dbo.RepairOrder DROP CONSTRAINT repairorder_changeparts_check;
ALTER TABLE dbo.RepairOrder ADD CHECK (ChangeParts BETWEEN 0 AND 100);
ALTER TABLE dbo.RepairOrder
    ADD COLUMN ChangeLaborMinutes integer NOT NULL DEFAULT 0 CHECK (ChangeLaborMinutes BETWEEN 0 AND 480),
    ADD COLUMN ChangeLaborRate numeric(18,2) NOT NULL DEFAULT 0 CHECK (ChangeLaborRate>=0),
    ADD COLUMN ChangePartName text,
    ADD COLUMN ChangePartPrice numeric(18,2) CHECK (ChangePartPrice>=0),
    ADD COLUMN RepairStartedAt timestamptz,
    ADD CHECK (ChangeId IS NULL OR ChangeParts>0 OR ChangeLaborMinutes>0);
