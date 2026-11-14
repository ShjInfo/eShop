ALTER TABLE dbo.SettlementMirror
    ADD COLUMN PeriodStart date,
    ADD COLUMN PeriodEnd date,
    ADD COLUMN ConfirmedAmount numeric(18,4),
    ADD CONSTRAINT CK_SettlementMirror_Period CHECK (
        (PeriodStart IS NULL AND PeriodEnd IS NULL) OR
        (PeriodStart IS NOT NULL AND PeriodEnd IS NOT NULL AND PeriodStart<=PeriodEnd)),
    ADD CONSTRAINT CK_SettlementMirror_Confirmed CHECK (ConfirmedAmount IS NULL OR ConfirmedAmount>=0);

CREATE TABLE dbo.SettlementDifference(
    SettlementKey uuid PRIMARY KEY REFERENCES dbo.SettlementMirror(SettlementKey),
    Amount numeric(19,4) NOT NULL CHECK (Amount<>0),
    DifferenceType varchar(20) CHECK (DifferenceType IN ('Supplement','Deduction','OnHold')),
    Status smallint NOT NULL DEFAULT 0 CHECK (Status IN (0,1)),
    Note varchar(500),
    ResolvedBy uuid,
    ResolvedOnUtc timestamptz,
    CHECK ((Status=0 AND DifferenceType IS NULL AND Note IS NULL AND ResolvedBy IS NULL AND ResolvedOnUtc IS NULL)
        OR (Status=1 AND DifferenceType IS NOT NULL AND Note IS NOT NULL AND ResolvedBy IS NOT NULL AND ResolvedOnUtc IS NOT NULL))
);

CREATE UNIQUE INDEX UX_FundTransaction_SettlementSource ON dbo.FundTransaction(SourceId)
    WHERE SourceType='Settlement';
