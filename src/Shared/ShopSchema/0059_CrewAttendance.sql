ALTER TABLE dbo.CrewQuote ADD COLUMN WorkLocation text;
ALTER TABLE dbo.CrewAssignment ADD COLUMN CheckedInAt timestamptz;
ALTER TABLE dbo.CrewAssignment ADD COLUMN CheckedOutAt timestamptz;
ALTER TABLE dbo.CrewAssignment ADD CONSTRAINT CK_CrewAssignment_Attendance CHECK (
    CheckedOutAt IS NULL OR (CheckedInAt IS NOT NULL AND CheckedOutAt>CheckedInAt)
);
