CREATE TABLE dbo.PosLossPolicy(
    Id int PRIMARY KEY CHECK(Id=1),
    Rules jsonb NOT NULL,
    Revision uuid NOT NULL
);

CREATE TABLE dbo.PosLossEvent(
    Id uuid PRIMARY KEY,
    Type varchar(24) NOT NULL CHECK(Type IN ('DuplicateScan','Discount','RefundAmount','RefundCount','CloseDifference')),
    Mode varchar(12) NOT NULL,
    Cashier uuid NOT NULL,
    OperationHash varchar(64) NOT NULL,
    PolicyRevision uuid NOT NULL,
    Action varchar(10) NOT NULL CHECK(Action IN ('Warn','Block','Approve')),
    Value numeric NOT NULL,
    Threshold numeric NOT NULL,
    Detail varchar(1600) NOT NULL,
    CreatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    ExpiresOnUtc timestamptz,
    Status varchar(12) NOT NULL CHECK(Status IN ('Logged','Pending','Approved','Rejected','Used')),
    DecidedBy uuid,
    DecidedOnUtc timestamptz,
    Reason varchar(500)
);
CREATE INDEX IX_PosLossEvent_Search ON dbo.PosLossEvent(Mode,CreatedOnUtc DESC,Id);
CREATE INDEX IX_PosLossEvent_Operation ON dbo.PosLossEvent(Mode,Cashier,OperationHash,PolicyRevision,Type);
