ALTER TABLE dbo.ShopInstance ADD COLUMN PosDayCut time NOT NULL DEFAULT '00:00';
ALTER TABLE dbo.PosShift ADD COLUMN BusinessDay date;
UPDATE dbo.PosShift SET BusinessDay=(OpenedOnUtc AT TIME ZONE 'Asia/Shanghai')::date;
ALTER TABLE dbo.PosShift ALTER COLUMN BusinessDay SET NOT NULL;
CREATE INDEX IX_PosShift_BusinessDay ON dbo.PosShift(BusinessDay);

CREATE TABLE dbo.PosShiftCloseSnapshot (
    ShiftId bigint PRIMARY KEY REFERENCES dbo.PosShift(Id),
    Snapshot jsonb NOT NULL
);

CREATE TABLE dbo.PosDayCloseSnapshot (
    BusinessDay date PRIMARY KEY,
    Snapshot jsonb NOT NULL
);

CREATE FUNCTION dbo.pos_protect_close_snapshot() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'POS close snapshots are immutable';
END;
$$;

CREATE TRIGGER TR_PosShiftCloseSnapshot_Immutable BEFORE UPDATE OR DELETE ON dbo.PosShiftCloseSnapshot
    FOR EACH ROW EXECUTE FUNCTION dbo.pos_protect_close_snapshot();
CREATE TRIGGER TR_PosDayCloseSnapshot_Immutable BEFORE UPDATE OR DELETE ON dbo.PosDayCloseSnapshot
    FOR EACH ROW EXECUTE FUNCTION dbo.pos_protect_close_snapshot();
