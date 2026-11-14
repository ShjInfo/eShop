CREATE TABLE dbo.FundAccount(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    AccountKey uuid NOT NULL UNIQUE,
    Name varchar(120) NOT NULL CHECK (length(btrim(Name)) > 0),
    Kind smallint NOT NULL CHECK (Kind BETWEEN 0 AND 3),
    BankName varchar(120),
    AccountNo varchar(80),
    CurrencyCode char(3) NOT NULL DEFAULT 'CNY' CHECK (CurrencyCode = 'CNY'),
    IsDefault boolean NOT NULL DEFAULT false,
    IsActive boolean NOT NULL DEFAULT true,
    RowVersion bigint NOT NULL DEFAULT 1 CHECK (RowVersion > 0)
);

CREATE TABLE dbo.FundTransaction(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    TransactionKey uuid NOT NULL UNIQUE,
    FundAccountId bigint NOT NULL REFERENCES dbo.FundAccount(Id),
    Direction smallint NOT NULL CHECK (Direction IN (1, 2)),
    Amount numeric(18,4) NOT NULL CHECK (Amount > 0 AND Amount <> 'NaN'::numeric),
    CounterAccountId bigint REFERENCES dbo.FundAccount(Id),
    SourceType varchar(30) NOT NULL CHECK (SourceType IN
        ('ManualReceipt','ManualPayment','PurchasePayment','Refund','Settlement','Opening','Adjustment')),
    SourceId uuid NOT NULL,
    OccurredOnUtc timestamptz NOT NULL,
    RequestedOnUtc timestamptz,
    IdempotencyKey varchar(160) NOT NULL UNIQUE,
    Remark varchar(500),
    CreatedBy uuid NOT NULL,
    CreatedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    BalanceAfter numeric NOT NULL,
    ReversesTransactionId bigint UNIQUE REFERENCES dbo.FundTransaction(Id),
    CHECK (CounterAccountId IS DISTINCT FROM FundAccountId),
    CHECK (ReversesTransactionId IS NULL OR SourceType = 'Adjustment')
);
CREATE INDEX IX_FundTransaction_AccountTime ON dbo.FundTransaction(FundAccountId, OccurredOnUtc DESC, Id DESC);
CREATE INDEX IX_FundTransaction_Source ON dbo.FundTransaction(SourceType, SourceId);

-- An alternate request header replaying a transaction key stays bound to that transaction.
CREATE TABLE dbo.FundTransactionRequest(
    RequestKey varchar(160) PRIMARY KEY,
    FundTransactionId bigint NOT NULL REFERENCES dbo.FundTransaction(Id)
);

CREATE FUNCTION dbo.reject_fund_transaction_mutation() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Fund transactions are append-only' USING ERRCODE = '55000';
END;
$$;

CREATE TRIGGER TR_FundTransaction_AppendOnly
BEFORE UPDATE OR DELETE ON dbo.FundTransaction
FOR EACH ROW EXECUTE FUNCTION dbo.reject_fund_transaction_mutation();

INSERT INTO dbo.FundAccount(AccountKey, Name, Kind, IsDefault) VALUES
    ('9b8ee37b-8c39-4445-9077-04904d465b01', 'CASH', 0, true),
    ('9b8ee37b-8c39-4445-9077-04904d465b02', 'PLATFORM', 2, true);
