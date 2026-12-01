CREATE SCHEMA IF NOT EXISTS platform_finance;

-- The platform entity is outside dbo.shop and has no commerce identity.
CREATE TABLE IF NOT EXISTS platform_finance.account_set (
    id smallint PRIMARY KEY CHECK (id=1),
    legal_name text CHECK (length(trim(legal_name)) BETWEEN 1 AND 160),
    confirmed_by uuid,
    confirmed_at timestamptz,
    CHECK ((legal_name IS NULL AND confirmed_by IS NULL AND confirmed_at IS NULL)
        OR (legal_name IS NOT NULL AND confirmed_by IS NOT NULL AND confirmed_at IS NOT NULL))
);
INSERT INTO platform_finance.account_set(id) VALUES(1) ON CONFLICT DO NOTHING;

CREATE TABLE IF NOT EXISTS platform_finance.bank_account (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    account_set_id smallint NOT NULL DEFAULT 1 REFERENCES platform_finance.account_set(id),
    label text NOT NULL UNIQUE CHECK (length(trim(label)) BETWEEN 1 AND 80),
    registered_by uuid NOT NULL,
    registered_at timestamptz NOT NULL DEFAULT now()
);

ALTER TABLE platform_finance.bank_account ADD COLUMN IF NOT EXISTS active boolean NOT NULL DEFAULT true;

CREATE TABLE IF NOT EXISTS platform_finance.bank_account_change (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    bank_account_id bigint NOT NULL REFERENCES platform_finance.bank_account(id),
    action text NOT NULL CHECK (action IN ('rename','disable')),
    old_label text NOT NULL,
    new_label text NOT NULL,
    reason text NOT NULL,
    actor uuid NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS platform_finance.reconciliation_export (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    month_start date NOT NULL,
    shop_id integer,
    format text NOT NULL CHECK (format IN ('csv','pdf')),
    actor uuid NOT NULL,
    row_count integer NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS platform_finance.fee_voucher (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    account_set_id smallint NOT NULL DEFAULT 1 REFERENCES platform_finance.account_set(id),
    month_start date NOT NULL,
    shop_id integer NOT NULL,
    campaign_id bigint,
    shop_fee_month date GENERATED ALWAYS AS (CASE WHEN campaign_id IS NULL THEN month_start END) STORED,
    kind text NOT NULL CHECK (kind IN ('bill','receipt')),
    reference text NOT NULL,
    receipt_reference text GENERATED ALWAYS AS (CASE WHEN kind='receipt' AND campaign_id IS NULL THEN reference END) STORED,
    posting_date date NOT NULL,
    transaction_fee numeric(22,2) NOT NULL DEFAULT 0,
    tool_fee numeric(22,2) NOT NULL DEFAULT 0,
    groupbuy_fee numeric(22,2) NOT NULL DEFAULT 0,
    cash_amount numeric(22,2) NOT NULL DEFAULT 0,
    bank_account_id bigint REFERENCES platform_finance.bank_account(id),
    legacy boolean NOT NULL DEFAULT false,
    actor uuid,
    actor_subject text,
    recorded_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY(shop_fee_month,shop_id) REFERENCES billing.platform_shop_fee_month(month_start,shop_id),
    FOREIGN KEY(month_start,shop_id,receipt_reference)
        REFERENCES billing.platform_shop_fee_receipt(month_start,shop_id,reference),
    FOREIGN KEY(campaign_id,shop_id) REFERENCES groupbuy.settlement(campaign_id,shop_id),
    CHECK (extract(day FROM month_start)=1),
    CHECK (actor IS NOT NULL OR length(trim(actor_subject))>0 AND actor_subject IS NOT NULL),
    CHECK ((campaign_id IS NULL AND groupbuy_fee=0)
        OR (campaign_id IS NOT NULL AND transaction_fee=0 AND tool_fee=0
            AND ((kind='bill' AND groupbuy_fee>0) OR (kind='receipt' AND groupbuy_fee=0)))),
    CHECK ((kind='bill' AND bank_account_id IS NULL AND cash_amount=0)
        OR (kind='receipt' AND transaction_fee=0 AND tool_fee=0 AND cash_amount>0
            AND ((legacy AND bank_account_id IS NULL) OR (NOT legacy AND bank_account_id IS NOT NULL))))
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_fee_shop_source
    ON platform_finance.fee_voucher(month_start,shop_id,kind,reference) WHERE campaign_id IS NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_groupbuy_fee_bill
    ON platform_finance.fee_voucher(campaign_id,shop_id) WHERE campaign_id IS NOT NULL AND kind='bill';
CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_fee_bank_reference
    ON platform_finance.fee_voucher(bank_account_id,reference) WHERE kind='receipt' AND NOT legacy;
CREATE INDEX IF NOT EXISTS ix_platform_fee_voucher_month_id
    ON platform_finance.fee_voucher(month_start,id DESC);

-- A corrected bill keeps the original voucher and posts a reversal; re-billing adds
-- a new round instead of overwriting or deleting the confirmed document.
ALTER TABLE platform_finance.fee_voucher ADD COLUMN IF NOT EXISTS billing_round integer NOT NULL DEFAULT 1;
DROP INDEX IF EXISTS platform_finance.ux_platform_fee_bill_voucher;
CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_fee_bill_round
    ON platform_finance.fee_voucher(month_start,shop_id,billing_round) WHERE kind='bill' AND campaign_id IS NULL;

-- Red-ink reversal of one platform fee bill. The original voucher stays immutable.
CREATE TABLE IF NOT EXISTS platform_finance.bill_reversal (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    voucher_id bigint NOT NULL UNIQUE REFERENCES platform_finance.fee_voucher(id),
    month_start date NOT NULL,
    shop_id integer NOT NULL,
    transaction_fee numeric(22,2) NOT NULL CHECK(transaction_fee>=0),
    tool_fee numeric(22,2) NOT NULL CHECK(tool_fee>=0),
    reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 200),
    actor uuid NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT now(),
    CHECK(transaction_fee+tool_fee>0)
);
CREATE INDEX IF NOT EXISTS ix_platform_bill_reversal_month
    ON platform_finance.bill_reversal(month_start,shop_id);

-- Older receipts did not capture a bank account. Allocation records the verified
-- account and value date without changing the original receipt voucher.
CREATE TABLE IF NOT EXISTS platform_finance.legacy_receipt_allocation (
    voucher_id bigint PRIMARY KEY REFERENCES platform_finance.fee_voucher(id),
    bank_account_id bigint NOT NULL REFERENCES platform_finance.bank_account(id),
    value_date date NOT NULL,
    reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 200),
    actor uuid NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT now()
);

CREATE OR REPLACE FUNCTION platform_finance.prevent_fee_voucher_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'platform_fee_voucher_is_immutable' USING ERRCODE='23514';
END $$;
DROP TRIGGER IF EXISTS platform_fee_voucher_immutable ON platform_finance.fee_voucher;
CREATE TRIGGER platform_fee_voucher_immutable BEFORE UPDATE OR DELETE ON platform_finance.fee_voucher
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();
DROP TRIGGER IF EXISTS platform_bill_reversal_immutable ON platform_finance.bill_reversal;
CREATE TRIGGER platform_bill_reversal_immutable BEFORE UPDATE OR DELETE ON platform_finance.bill_reversal
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();
DROP TRIGGER IF EXISTS platform_legacy_allocation_immutable ON platform_finance.legacy_receipt_allocation;
CREATE TRIGGER platform_legacy_allocation_immutable BEFORE UPDATE OR DELETE ON platform_finance.legacy_receipt_allocation
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();
DROP TRIGGER IF EXISTS platform_bank_change_immutable ON platform_finance.bank_account_change;
CREATE TRIGGER platform_bank_change_immutable BEFORE UPDATE OR DELETE ON platform_finance.bank_account_change
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();
DROP TRIGGER IF EXISTS platform_reconciliation_export_immutable ON platform_finance.reconciliation_export;
CREATE TRIGGER platform_reconciliation_export_immutable BEFORE UPDATE OR DELETE ON platform_finance.reconciliation_export
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();

-- Carry forward confirmed records only. Older receipts did not capture the bank account
-- or actual bank value date, so group them separately and retain their recorded date.
INSERT INTO platform_finance.fee_voucher(month_start,shop_id,kind,reference,posting_date,
    transaction_fee,tool_fee,legacy,actor,recorded_at)
SELECT month_start,shop_id,'bill',bill_reference,(billed_at AT TIME ZONE 'Asia/Shanghai')::date,
    transaction_fee,billed_tool_fee,true,billed_by,billed_at
FROM billing.platform_shop_fee_month f
WHERE billed_at IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM platform_finance.fee_voucher v WHERE v.month_start=f.month_start AND v.shop_id=f.shop_id
        AND v.kind='bill' AND v.campaign_id IS NULL)
ON CONFLICT DO NOTHING;

INSERT INTO platform_finance.fee_voucher(month_start,shop_id,kind,reference,posting_date,
    cash_amount,legacy,actor,recorded_at)
SELECT r.month_start,r.shop_id,'receipt',r.reference,(r.recorded_at AT TIME ZONE 'Asia/Shanghai')::date,
    r.amount,true,r.recorded_by,r.recorded_at
FROM billing.platform_shop_fee_receipt r
JOIN platform_finance.fee_voucher v ON v.month_start=r.month_start AND v.shop_id=r.shop_id AND v.kind='bill' AND v.campaign_id IS NULL
WHERE NOT EXISTS (
    SELECT 1 FROM platform_finance.fee_voucher old WHERE old.month_start=r.month_start AND old.shop_id=r.shop_id
        AND old.kind='receipt' AND old.reference=r.reference AND old.campaign_id IS NULL)
ON CONFLICT DO NOTHING;

CREATE OR REPLACE VIEW platform_finance.groupbuy_fee_source AS
SELECT s.campaign_id,s.shop_id,s.fee,
       (COALESCE(settled.created_at,c.published_at) AT TIME ZONE 'Asia/Shanghai')::date PostingDate,
       COALESCE(NULLIF(trim(settled.subject),''),'groupbuy:history') ActorSubject
FROM groupbuy.settlement s
JOIN groupbuy.campaign c ON c.id=s.campaign_id
LEFT JOIN LATERAL (
    SELECT subject,created_at FROM groupbuy.audit
    WHERE campaign_id=c.id AND from_status=4 AND to_status=5 ORDER BY id DESC LIMIT 1
) settled ON true
WHERE c.status IN (5,6) AND s.fee>0 AND COALESCE(settled.created_at,c.published_at) IS NOT NULL;

CREATE OR REPLACE FUNCTION platform_finance.post_groupbuy_fees(campaign_key bigint) RETURNS void
LANGUAGE sql AS $$
INSERT INTO platform_finance.fee_voucher(month_start,shop_id,campaign_id,kind,reference,posting_date,groupbuy_fee,actor_subject)
SELECT date_trunc('month',source.PostingDate)::date,source.shop_id,source.campaign_id,'bill',
    'GB-'||source.campaign_id||'-'||source.shop_id,source.PostingDate,source.fee,source.ActorSubject
FROM platform_finance.groupbuy_fee_source source
WHERE (campaign_key IS NULL OR source.campaign_id=campaign_key) AND NOT EXISTS (
    SELECT 1 FROM platform_finance.fee_voucher v WHERE v.campaign_id=source.campaign_id AND v.shop_id=source.shop_id AND v.kind='bill')
ON CONFLICT DO NOTHING;
$$;
SELECT platform_finance.post_groupbuy_fees(NULL);

-- The document amounts produce balanced debit/credit legs, including signed fee adjustments.
CREATE OR REPLACE VIEW platform_finance.fee_entry AS
SELECT v.id VoucherId,v.month_start,v.shop_id,entry.account_code,entry.bank_account_id,
    GREATEST(entry.signed_debit,0) Debit,GREATEST(-entry.signed_debit,0) Credit
FROM platform_finance.fee_voucher v
LEFT JOIN platform_finance.legacy_receipt_allocation a ON a.voucher_id=v.id
CROSS JOIN LATERAL (VALUES
  ('1122',NULL::bigint,v.transaction_fee+v.tool_fee+v.groupbuy_fee-v.cash_amount),
  ('6001-01',NULL::bigint,-v.transaction_fee),
  ('6001-02',NULL::bigint,-v.tool_fee),
  ('6001-03',NULL::bigint,-v.groupbuy_fee),
  (CASE WHEN v.legacy AND a.voucher_id IS NULL THEN '1012-01' ELSE '1002' END,
   CASE WHEN v.legacy THEN a.bank_account_id ELSE v.bank_account_id END,
   v.cash_amount)
) AS entry(account_code,bank_account_id,signed_debit)
WHERE entry.signed_debit<>0
UNION ALL
SELECT r.voucher_id,r.month_start,r.shop_id,entry.account_code,NULL::bigint,
    GREATEST(entry.signed_debit,0),GREATEST(-entry.signed_debit,0)
FROM platform_finance.bill_reversal r
CROSS JOIN LATERAL (VALUES
  ('1122',-(r.transaction_fee+r.tool_fee)),
  ('6001-01',r.transaction_fee),
  ('6001-02',r.tool_fee)
) AS entry(account_code,signed_debit)
WHERE entry.signed_debit<>0;

CREATE OR REPLACE VIEW platform_finance.fee_balance AS
SELECT v.month_start,v.shop_id,
    MAX(v.posting_date) FILTER(WHERE v.kind='bill') BillDate,
    MAX(v.id) FILTER(WHERE v.kind='bill') BillVoucherId,
    COALESCE(sum(v.transaction_fee+v.tool_fee) FILTER(WHERE v.kind='bill'),0)
        -COALESCE(MAX(r.reversed),0) Receivable,
    COALESCE(sum(v.cash_amount) FILTER(WHERE v.kind='receipt'),0) Received
FROM platform_finance.fee_voucher v
LEFT JOIN (
    SELECT month_start,shop_id,sum(transaction_fee+tool_fee) reversed
    FROM platform_finance.bill_reversal GROUP BY month_start,shop_id
) r ON r.month_start=v.month_start AND r.shop_id=v.shop_id
WHERE v.campaign_id IS NULL
GROUP BY v.month_start,v.shop_id;

CREATE OR REPLACE VIEW platform_finance.groupbuy_fee_balance AS
SELECT month_start,campaign_id,shop_id,
    MAX(posting_date) FILTER(WHERE kind='bill') BillDate,
    COALESCE(sum(groupbuy_fee) FILTER(WHERE kind='bill'),0) Receivable,
    COALESCE(sum(cash_amount) FILTER(WHERE kind='receipt'),0) Received
FROM platform_finance.fee_voucher WHERE campaign_id IS NOT NULL
GROUP BY month_start,campaign_id,shop_id;

-- Platform opening history is independent from shop books and monthly fee vouchers.
CREATE TABLE IF NOT EXISTS platform_finance.opening_record(
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    revision bigint NOT NULL UNIQUE CHECK(revision>0),
    opening_date date NOT NULL,
    cash numeric(22,2) NOT NULL CHECK(cash>=0),
    bank numeric(22,2) NOT NULL CHECK(bank>=0),
    receivable numeric(22,2) NOT NULL CHECK(receivable>=0),
    merchant_payable numeric(22,2) NOT NULL CHECK(merchant_payable>=0),
    other_assets numeric(22,2) NOT NULL CHECK(other_assets>=0),
    other_liabilities numeric(22,2) NOT NULL CHECK(other_liabilities>=0),
    equity numeric(22,2) NOT NULL,
    confirmed boolean NOT NULL,
    actor uuid NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT now(),
    CHECK(NOT confirmed OR cash+bank+receivable+other_assets=merchant_payable+other_liabilities+equity)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_opening_confirmed
    ON platform_finance.opening_record(confirmed) WHERE confirmed;
DROP TRIGGER IF EXISTS platform_opening_immutable ON platform_finance.opening_record;
CREATE TRIGGER platform_opening_immutable BEFORE UPDATE OR DELETE ON platform_finance.opening_record
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();
