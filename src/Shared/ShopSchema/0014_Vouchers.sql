CREATE TABLE dbo.Voucher (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    VoucherKey uuid NOT NULL UNIQUE,
    VoucherNumber varchar(30) UNIQUE,
    VoucherDate date NOT NULL,
    PeriodId bigint NOT NULL REFERENCES dbo.AccountingPeriod(Id),
    SourceType varchar(50) NOT NULL,
    SourceId uuid NOT NULL,
    Status integer NOT NULL DEFAULT 0 CHECK (Status IN (0,1,2)),
    TotalDebit numeric(22,4) NOT NULL CHECK (TotalDebit>=0),
    TotalCredit numeric(22,4) NOT NULL CHECK (TotalCredit>=0),
    IsReversal boolean NOT NULL DEFAULT false,
    ReversalOfVoucherId bigint UNIQUE REFERENCES dbo.Voucher(Id),
    PostedOnUtc timestamptz,
    PostedBy uuid,
    CreatedBy uuid NOT NULL,
    RequestHash char(64) NOT NULL,
    Memo varchar(500),
    CHECK (IsReversal=(ReversalOfVoucherId IS NOT NULL)),
    CHECK ((Status=0 AND VoucherNumber IS NULL AND PostedOnUtc IS NULL AND PostedBy IS NULL)
        OR (Status IN (1,2) AND VoucherNumber IS NOT NULL AND PostedOnUtc IS NOT NULL AND PostedBy IS NOT NULL))
);
-- Keep the source reserved after red reversal as well as while posted.
CREATE UNIQUE INDEX UQ_Voucher_Source ON dbo.Voucher(SourceType,SourceId) WHERE Status IN (1,2) AND NOT IsReversal;
CREATE INDEX IX_Voucher_Date ON dbo.Voucher(VoucherDate,Id);

CREATE TABLE dbo.VoucherEntry (
    VoucherId bigint NOT NULL REFERENCES dbo.Voucher(Id),
    LineNo integer NOT NULL CHECK (LineNo>0),
    AccountId bigint NOT NULL REFERENCES dbo.Account(Id),
    Debit numeric(22,4) NOT NULL,
    Credit numeric(22,4) NOT NULL,
    CurrencyCode char(3) NOT NULL DEFAULT 'CNY' CHECK (CurrencyCode='CNY'),
    SupplierId bigint CHECK (SupplierId>0),
    CustomerId bigint CHECK (CustomerId>0),
    ProductId bigint CHECK (ProductId>0),
    WarehouseId bigint CHECK (WarehouseId>0),
    AuxiliaryKey varchar(200),
    Summary varchar(500),
    PRIMARY KEY(VoucherId,LineNo),
    CHECK ((Debit>0 AND Credit=0) OR (Credit>0 AND Debit=0))
);

CREATE FUNCTION dbo.voucher_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE v_id bigint;
BEGIN
    IF TG_TABLE_NAME='voucher' THEN
        IF TG_OP='UPDATE' AND (NEW.PeriodId<>OLD.PeriodId OR NEW.VoucherDate<>OLD.VoucherDate) THEN
            RAISE EXCEPTION 'voucher_period_immutable' USING ERRCODE='23514';
        END IF;
        IF TG_OP<>'DELETE' AND (TG_OP='INSERT' OR OLD.Status=0) THEN
            PERFORM 1 FROM dbo.AccountingPeriod p WHERE p.Id=NEW.PeriodId AND p.Status=0
                AND p.Year=extract(year FROM NEW.VoucherDate) AND p.Month=extract(month FROM NEW.VoucherDate) FOR SHARE;
            IF NOT FOUND THEN
                RAISE EXCEPTION 'voucher_period_invalid_or_closed' USING ERRCODE='23514';
            END IF;
        END IF;
        IF TG_OP<>'INSERT' AND OLD.Status<>0 AND NOT (TG_OP='UPDATE' AND OLD.Status=1 AND NEW.Status=2
            AND (to_jsonb(OLD)-'status')=(to_jsonb(NEW)-'status')) THEN
            RAISE EXCEPTION 'voucher_immutable' USING ERRCODE='23514';
        END IF;
    ELSE
        IF TG_OP<>'DELETE' AND NOT EXISTS (SELECT 1 FROM dbo.Account a WHERE a.Id=NEW.AccountId AND a.IsLeaf) THEN
            RAISE EXCEPTION 'voucher_account_not_leaf' USING ERRCODE='23514';
        END IF;
        FOR v_id IN SELECT DISTINCT id FROM unnest(ARRAY[
            CASE WHEN TG_OP<>'INSERT' THEN OLD.VoucherId END,
            CASE WHEN TG_OP<>'DELETE' THEN NEW.VoucherId END
        ]) AS ids(id) WHERE id IS NOT NULL ORDER BY id LOOP
            PERFORM 1 FROM dbo.Voucher v JOIN dbo.AccountingPeriod p ON p.Id=v.PeriodId
            WHERE v.Id=v_id AND v.Status=0 AND p.Status=0 FOR UPDATE OF v;
            IF NOT FOUND THEN
                RAISE EXCEPTION 'voucher_immutable' USING ERRCODE='23514';
            END IF;
        END LOOP;
    END IF;
    IF TG_OP='DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER VoucherImmutable BEFORE INSERT OR UPDATE OR DELETE ON dbo.Voucher
FOR EACH ROW EXECUTE FUNCTION dbo.voucher_guard();
CREATE TRIGGER VoucherEntryImmutable BEFORE INSERT OR UPDATE OR DELETE ON dbo.VoucherEntry
FOR EACH ROW EXECUTE FUNCTION dbo.voucher_guard();

CREATE FUNCTION dbo.voucher_check_balance() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE v_id bigint; affected bigint[];
BEGIN
    IF TG_TABLE_NAME='voucher' THEN
        affected := ARRAY[NEW.Id];
    ELSE
        affected := ARRAY[CASE WHEN TG_OP<>'INSERT' THEN OLD.VoucherId END,
                          CASE WHEN TG_OP<>'DELETE' THEN NEW.VoucherId END];
    END IF;
    FOR v_id IN SELECT DISTINCT id FROM unnest(affected) AS ids(id) WHERE id IS NOT NULL LOOP
        IF EXISTS (
            SELECT 1 FROM dbo.Voucher v
            LEFT JOIN LATERAL (SELECT COALESCE(sum(Debit),0) debit,COALESCE(sum(Credit),0) credit
                FROM dbo.VoucherEntry WHERE VoucherId=v.Id) e ON true
            WHERE v.Id=v_id AND (v.TotalDebit<>v.TotalCredit OR v.TotalDebit<>e.debit OR v.TotalCredit<>e.credit
                OR (v.Status=2 AND NOT EXISTS (SELECT 1 FROM dbo.Voucher r WHERE r.ReversalOfVoucherId=v.Id AND r.Status=1))
                OR (v.IsReversal AND NOT EXISTS (SELECT 1 FROM dbo.Voucher o WHERE o.Id=v.ReversalOfVoucherId AND o.Status=2)))
        ) THEN
            RAISE EXCEPTION 'voucher_unbalanced_or_invalid_reversal' USING ERRCODE='23514';
        END IF;
    END LOOP;
    RETURN NULL;
END $$;

CREATE CONSTRAINT TRIGGER VoucherBalance AFTER INSERT OR UPDATE ON dbo.Voucher
DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION dbo.voucher_check_balance();
CREATE CONSTRAINT TRIGGER VoucherEntryBalance AFTER INSERT OR UPDATE OR DELETE ON dbo.VoucherEntry
DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION dbo.voucher_check_balance();

INSERT INTO dbo.Account(AccountCode,Name,Category,Direction,Level,Auxiliary)
VALUES ('1901','待处理财产损溢',1,1,1,'Product/Warehouse'),
       ('1409','调拨在途库存',1,1,1,'Product/Warehouse');

-- Configurable secondary legs. Both sides of a single-account rule start with the same account.
INSERT INTO dbo.AccountMapping(BusinessEvent,DebitAccountCode,CreditAccountCode,Auxiliary)
SELECT event,code,code,auxiliary
FROM (VALUES
    ('PurchaseTax','222102','Supplier'),
    ('PurchaseRounding','220201','Supplier'),
    ('CustomerAdvance','2203','Customer/Order'),
    ('RefundReceivable','1122','Customer/Order'),
    ('SettlementFee','6601','Platform/Order'),
    ('SettlementDifference','1221','Platform/Order'),
    ('StocktakeDifference','1901','Product/Warehouse'),
    ('StockTransferTransit','1409','Product/Warehouse'),
    ('FundCash','1001','FundAccount'),
    ('FundBank','1002','FundAccount'),
    ('FundWallet','1012','FundAccount'),
    ('FundOpeningOffset','3101','FundAccount')
) rule(event,code,auxiliary);
