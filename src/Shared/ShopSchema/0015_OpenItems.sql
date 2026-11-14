-- Preserve the P2 payment projection separately from the P3 applied amount.
ALTER TABLE dbo.AccountsReceivable ADD COLUMN ProjectedSettledAmount numeric(18,4) NOT NULL DEFAULT 0;
DO $$
DECLARE rule record;
BEGIN
    FOR rule IN SELECT conname FROM pg_constraint WHERE conrelid='dbo.accountsreceivable'::regclass AND contype='c'
        AND (pg_get_constraintdef(oid) LIKE '%(refundedamount + settledamount)%'
            OR pg_get_constraintdef(oid) LIKE '%status = ANY%')
    LOOP
        EXECUTE format('ALTER TABLE dbo.AccountsReceivable DROP CONSTRAINT %I',rule.conname);
    END LOOP;
END $$;
UPDATE dbo.AccountsReceivable SET ProjectedSettledAmount=SettledAmount,SettledAmount=0,
    Status=CASE WHEN RefundedAmount=Amount THEN 3 ELSE 0 END;
ALTER TABLE dbo.AccountsReceivable ADD CONSTRAINT CK_AR_OpenItem CHECK
    (Status BETWEEN 0 AND 3 AND SettledAmount+RefundedAmount<=Amount
     AND ProjectedSettledAmount>=0 AND ProjectedSettledAmount+RefundedAmount<=Amount);
ALTER TABLE dbo.AccountsPayable ADD COLUMN OpeningSettledAmount numeric(18,4) NOT NULL DEFAULT 0;
UPDATE dbo.AccountsPayable SET OpeningSettledAmount=SettledAmount,Status=CASE
    WHEN SettledAmount=0 THEN 0 WHEN SettledAmount>=abs(Amount) THEN 2 ELSE 1 END;
ALTER TABLE dbo.AccountsPayable ADD CONSTRAINT CK_AP_OpenItem CHECK
    (Status BETWEEN 0 AND 3 AND SettledAmount BETWEEN 0 AND abs(Amount)
     AND OpeningSettledAmount BETWEEN 0 AND SettledAmount);

CREATE TABLE dbo.PaymentAllocation (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    AllocationKey uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    FundTransactionId bigint REFERENCES dbo.FundTransaction(Id),
    SettlementKey uuid REFERENCES dbo.SettlementMirror(SettlementKey),
    AdvanceVoucherId bigint REFERENCES dbo.Voucher(Id),
    CreditPayableKey uuid REFERENCES dbo.AccountsPayable(PayableKey),
    PayableKey uuid REFERENCES dbo.AccountsPayable(PayableKey),
    ReceivableKey uuid REFERENCES dbo.AccountsReceivable(ReceivableKey),
    Amount numeric(18,4) NOT NULL CHECK (Amount>0 AND Amount<>'NaN'::numeric),
    AllocatedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    AllocatedBy uuid,
    CHECK (num_nonnulls(SettlementKey,CreditPayableKey,AdvanceVoucherId)=1 AND
               (FundTransactionId IS NULL OR AdvanceVoucherId IS NOT NULL)
           OR num_nonnulls(SettlementKey,CreditPayableKey,AdvanceVoucherId)=0 AND FundTransactionId IS NOT NULL),
    CHECK (AdvanceVoucherId IS NULL OR ReceivableKey IS NOT NULL),
    CHECK (num_nonnulls(PayableKey,ReceivableKey)=1),
    CHECK (SettlementKey IS NULL OR ReceivableKey IS NOT NULL),
    CHECK (CreditPayableKey IS NULL OR (PayableKey IS NOT NULL AND CreditPayableKey<>PayableKey))
);
CREATE INDEX IX_PaymentAllocation_Advance ON dbo.PaymentAllocation(AdvanceVoucherId);
CREATE INDEX IX_PaymentAllocation_Fund ON dbo.PaymentAllocation(FundTransactionId);
CREATE INDEX IX_PaymentAllocation_Settlement ON dbo.PaymentAllocation(SettlementKey);
CREATE INDEX IX_PaymentAllocation_Payable ON dbo.PaymentAllocation(PayableKey,AllocatedOnUtc);
CREATE INDEX IX_PaymentAllocation_Credit ON dbo.PaymentAllocation(CreditPayableKey,AllocatedOnUtc);
CREATE INDEX IX_PaymentAllocation_Receivable ON dbo.PaymentAllocation(ReceivableKey,AllocatedOnUtc);

-- Confirmed legacy settlements are cleared on their original order up to the AR then available.
WITH candidates AS (
    SELECT a.ReceivableKey,m.SettlementKey,GREATEST(m.SettledOnUtc,COALESCE((SELECT max(d.DeliveredOnUtc) FROM dbo.SalesDelivery d
            WHERE d.ShopOrderId=a.ShopOrderId AND d.Status=1), a.DueDate::timestamp AT TIME ZONE 'UTC')) Occurred,
        a.Amount-a.RefundedAmount Available,GREATEST(0,m.GrossAmount-m.RefundAmount) Capacity
    FROM dbo.AccountsReceivable a JOIN dbo.ShopOrder o ON o.Id=a.ShopOrderId
    JOIN dbo.SettlementMirror m ON m.PlatformShopOrderKey=o.PlatformShopOrderKey
        AND m.PlatformOrderGroupKey=o.PlatformOrderGroupKey
    WHERE m.SettlementStatus=1 AND m.ConfirmedAmount IS NOT NULL AND m.SettledOnUtc IS NOT NULL
), applied AS (
    SELECT *,LEAST(Capacity,GREATEST(0,Available-COALESCE(sum(Capacity) OVER (
        PARTITION BY ReceivableKey ORDER BY Occurred,SettlementKey ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING),0))) Amount
    FROM candidates
), inserted AS (
    INSERT INTO dbo.PaymentAllocation(SettlementKey,ReceivableKey,Amount,AllocatedOnUtc)
    SELECT SettlementKey,ReceivableKey,Amount,Occurred FROM applied WHERE Amount>0
    RETURNING ReceivableKey,Amount
)
UPDATE dbo.AccountsReceivable a SET SettledAmount=x.Total,
    Status=CASE WHEN x.Total+a.RefundedAmount>=a.Amount THEN 2 ELSE 1 END
FROM (SELECT ReceivableKey,sum(Amount) Total FROM inserted GROUP BY ReceivableKey) x
WHERE a.ReceivableKey=x.ReceivableKey;

CREATE FUNCTION dbo.reject_payment_allocation_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'payment_allocation_immutable' USING ERRCODE='55000';
END $$;
CREATE TRIGGER PaymentAllocationImmutable BEFORE UPDATE OR DELETE ON dbo.PaymentAllocation
FOR EACH ROW EXECUTE FUNCTION dbo.reject_payment_allocation_mutation();

-- A payout releases the applied portion on the AR while keeping the original source consumed.
CREATE TABLE dbo.PaymentAllocationReversal (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    ReversalKey uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    AllocationId bigint NOT NULL REFERENCES dbo.PaymentAllocation(Id),
    RefundKey uuid NOT NULL REFERENCES dbo.ShopRefund(RefundKey),
    Amount numeric(18,4) NOT NULL CHECK (Amount>0 AND Amount<>'NaN'::numeric),
    ReversedOnUtc timestamptz NOT NULL,
    ReversedBy uuid NOT NULL,
    UNIQUE (AllocationId,RefundKey)
);
CREATE INDEX IX_PaymentAllocationReversal_Refund ON dbo.PaymentAllocationReversal(RefundKey);
CREATE TRIGGER PaymentAllocationReversalImmutable BEFORE UPDATE OR DELETE ON dbo.PaymentAllocationReversal
FOR EACH ROW EXECUTE FUNCTION dbo.reject_payment_allocation_mutation();
