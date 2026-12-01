CREATE TABLE IF NOT EXISTS platform_finance.groupbuy_fee_center (
    voucher_id bigint PRIMARY KEY REFERENCES platform_finance.fee_voucher(id),
    district_id uuid REFERENCES community.district(id)
);

-- A rebilled store may move later. Freeze the originally confirmed assignment on the bill.
CREATE OR REPLACE FUNCTION platform_finance.capture_groupbuy_fee_center() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM groupbuy.audit a WHERE a.campaign_id=NEW.campaign_id
        AND a.from_status=4 AND a.to_status=5 AND a.created_at=transaction_timestamp()) THEN
        INSERT INTO platform_finance.groupbuy_fee_center(voucher_id,district_id)
        SELECT NEW.id,CASE WHEN count(*)=1 THEN (array_agg(d.id))[1] END
        FROM community.district d
        WHERE (d.document->>'active')::boolean AND d.document->'shops' @> jsonb_build_array(NEW.shop_id);
    ELSE
        PERFORM platform_finance.backfill_groupbuy_fee_center(NEW.id);
    END IF;
    RETURN NEW;
END $$;

-- Restore past attribution only where a recorded district snapshot exists at settlement.
CREATE OR REPLACE FUNCTION platform_finance.backfill_groupbuy_fee_center(bill_id bigint) RETURNS void LANGUAGE sql AS $$
INSERT INTO platform_finance.groupbuy_fee_center(voucher_id,district_id)
SELECT v.id, proven.district_id
FROM platform_finance.fee_voucher v
LEFT JOIN LATERAL (
    SELECT a.created_at settled_at FROM groupbuy.audit a
    WHERE a.campaign_id=v.campaign_id AND a.from_status=4 AND a.to_status=5 ORDER BY a.id DESC LIMIT 1
) event ON true
LEFT JOIN LATERAL (
    SELECT (array_agg(s.district_id))[1] district_id
    FROM (
        SELECT DISTINCT ON (a.district_id) a.district_id,a.detail
        FROM community.audit a WHERE a.created_at<=event.settled_at AND a.detail ? 'shops' AND a.detail ? 'active'
        ORDER BY a.district_id,a.version DESC
    ) s
    WHERE (s.detail->>'active')::boolean AND s.detail->'shops' @> jsonb_build_array(v.shop_id)
    HAVING count(*)=1
) proven ON true
WHERE v.id=bill_id AND v.kind='bill' AND v.campaign_id IS NOT NULL
ON CONFLICT DO NOTHING;
$$;

SELECT platform_finance.backfill_groupbuy_fee_center(v.id)
FROM platform_finance.fee_voucher v
WHERE v.kind='bill' AND v.campaign_id IS NOT NULL AND NOT EXISTS (
    SELECT 1 FROM platform_finance.groupbuy_fee_center c WHERE c.voucher_id=v.id);
DROP TRIGGER IF EXISTS capture_groupbuy_fee_center ON platform_finance.fee_voucher;
CREATE TRIGGER capture_groupbuy_fee_center AFTER INSERT ON platform_finance.fee_voucher
    FOR EACH ROW WHEN (NEW.kind='bill' AND NEW.campaign_id IS NOT NULL)
    EXECUTE FUNCTION platform_finance.capture_groupbuy_fee_center();
DROP TRIGGER IF EXISTS groupbuy_fee_center_immutable ON platform_finance.groupbuy_fee_center;
CREATE TRIGGER groupbuy_fee_center_immutable BEFORE UPDATE OR DELETE ON platform_finance.groupbuy_fee_center
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();

CREATE TABLE IF NOT EXISTS platform_finance.operating_expense (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    account_set_id smallint NOT NULL DEFAULT 1 REFERENCES platform_finance.account_set(id),
    district_id uuid REFERENCES community.district(id),
    headquarters boolean NOT NULL DEFAULT false CHECK (NOT headquarters OR district_id IS NULL),
    posting_date date NOT NULL,
    bank_account_id bigint NOT NULL REFERENCES platform_finance.bank_account(id),
    reference text NOT NULL CHECK (length(trim(reference)) BETWEEN 1 AND 200),
    description text NOT NULL CHECK (length(trim(description)) BETWEEN 1 AND 300),
    amount numeric(22,2) NOT NULL CHECK (amount>0),
    actor uuid NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (bank_account_id,reference)
);
CREATE INDEX IF NOT EXISTS ix_platform_operating_expense_posting_date ON platform_finance.operating_expense(posting_date,id);
DROP TRIGGER IF EXISTS operating_expense_immutable ON platform_finance.operating_expense;
CREATE TRIGGER operating_expense_immutable BEFORE UPDATE OR DELETE ON platform_finance.operating_expense
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();

CREATE OR REPLACE VIEW platform_finance.fee_bill_center AS
SELECT v.id bill_id,v.shop_id,v.campaign_id,v.month_start,v.posting_date,
    COALESCE(d.id::text,c.district_id::text,'unassigned') center_key
FROM platform_finance.fee_voucher v
LEFT JOIN billing.platform_shop_fee_month f ON v.campaign_id IS NULL AND f.shop_id=v.shop_id AND f.month_start=v.month_start
LEFT JOIN community.district d ON d.id=f.district_id
LEFT JOIN platform_finance.groupbuy_fee_center c ON c.voucher_id=v.id
WHERE v.kind='bill';

CREATE OR REPLACE VIEW platform_finance.responsibility_bill_balance AS
SELECT b.center_key,b.month_start,COALESCE(f.Receivable,g.Receivable,0) Receivable,
       COALESCE(f.Received,g.Received,0) Received
FROM platform_finance.fee_bill_center b
LEFT JOIN platform_finance.fee_balance f ON b.campaign_id IS NULL AND f.month_start=b.month_start AND f.shop_id=b.shop_id
LEFT JOIN platform_finance.groupbuy_fee_balance g ON g.campaign_id=b.campaign_id AND g.month_start=b.month_start AND g.shop_id=b.shop_id;

-- One journal view for both types of platform posting, with both billing and actual posting dates.
CREATE OR REPLACE VIEW platform_finance.journal_entry AS
SELECT COALESCE(b.center_key,'unassigned') center_key,v.month_start,v.posting_date,e.account_code,e.Debit,e.Credit
FROM platform_finance.fee_entry e
JOIN platform_finance.fee_voucher v ON v.id=e.VoucherId
LEFT JOIN platform_finance.fee_bill_center b ON b.shop_id=v.shop_id AND b.month_start=v.month_start
    AND b.campaign_id IS NOT DISTINCT FROM v.campaign_id
UNION ALL
SELECT COALESCE(e.district_id::text,CASE WHEN e.headquarters THEN 'hq' ELSE 'unassigned' END),
    date_trunc('month',e.posting_date)::date,e.posting_date,leg.code,leg.debit,leg.credit
FROM platform_finance.operating_expense e
CROSS JOIN LATERAL (VALUES ('6602',e.amount,0::numeric),('1002',0::numeric,e.amount)) leg(code,debit,credit);
ALTER TABLE platform_finance.bank_account ADD COLUMN IF NOT EXISTS district_id uuid REFERENCES community.district(id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_bank_scope_label
    ON platform_finance.bank_account(district_id,label) NULLS NOT DISTINCT;
ALTER TABLE platform_finance.bank_account DROP CONSTRAINT IF EXISTS bank_account_label_key;
