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
LEFT JOIN platform_finance.groupbuy_fee_balance g ON g.campaign_id=b.campaign_id AND g.month_start=b.month_start AND g.shop_id=b.shop_id
WHERE b.campaign_id IS NOT NULL OR b.bill_id=f.BillVoucherId;

ALTER TABLE platform_finance.bank_account ADD COLUMN IF NOT EXISTS district_id uuid REFERENCES community.district(id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_bank_scope_label
    ON platform_finance.bank_account(district_id,label) NULLS NOT DISTINCT;
ALTER TABLE platform_finance.bank_account DROP CONSTRAINT IF EXISTS bank_account_label_key;

CREATE TABLE IF NOT EXISTS platform_finance.gl_account (
    code text PRIMARY KEY,
    name text NOT NULL,
    requires_bank boolean NOT NULL DEFAULT false
);
INSERT INTO platform_finance.gl_account(code,name,requires_bank) VALUES
    ('1001','库存现金',false),('1002','银行存款',true),('1012-01','历史到账待归集',false),
    ('1229','期初其他资产待细分',false),('2249','期初其他负债待细分',false),('4000','期初权益待细分',false),
    ('1122','应收账款',false),('1123','预付账款',false),('1221','其他应收款',false),
    ('1601','固定资产',false),('1602','累计折旧',false),('1801','长期待摊费用',false),
    ('2001','短期借款',false),('2202','应付账款',false),('2203','预收账款',false),('2241','其他应付款',false),
    ('2241-01','商户代收待结算款',false),
    ('2501','长期借款',false),('4001','实收资本',false),('4002','资本公积',false),('4103','本年利润',false),
    ('6001-01','交易服务费',false),('6001-02','工具费',false),('6001-03','集采服务费',false),
    ('6051','其他业务收入',false),('6117','其他收益',false),('6301','营业外收入',false),
    ('6602','管理费用',false),('6603','财务费用',false),('6711','营业外支出',false)
ON CONFLICT DO NOTHING;

CREATE TABLE IF NOT EXISTS platform_finance.gl_period (
    period date PRIMARY KEY CHECK (extract(day from period)=1),
    closed boolean NOT NULL DEFAULT false
);
CREATE TABLE IF NOT EXISTS platform_finance.gl_voucher (
    id uuid PRIMARY KEY,
    posting_date date NOT NULL,
    center_key text NOT NULL CHECK(center_key='hq'),
    summary text NOT NULL,
    source_reference text,
    state text NOT NULL CHECK(state IN ('draft','posted')),
    revision integer NOT NULL DEFAULT 1 CHECK(revision>0),
    actor uuid NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now(),
    reversed_voucher uuid UNIQUE REFERENCES platform_finance.gl_voucher(id),
    lines jsonb NOT NULL
);
ALTER TABLE platform_finance.gl_voucher DROP CONSTRAINT IF EXISTS gl_voucher_center_key_check;
ALTER TABLE platform_finance.gl_voucher ADD CONSTRAINT gl_voucher_center_key_check CHECK (
    center_key IN ('hq','unassigned') OR center_key ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$');
CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_gl_posted_reference
    ON platform_finance.gl_voucher(source_reference)
    WHERE state='posted' AND source_reference IS NOT NULL AND reversed_voucher IS NULL;
ALTER TABLE platform_finance.gl_voucher ADD COLUMN IF NOT EXISTS settles_voucher uuid REFERENCES platform_finance.gl_voucher(id);
CREATE INDEX IF NOT EXISTS ix_platform_gl_settlement ON platform_finance.gl_voucher(settles_voucher)
    WHERE settles_voucher IS NOT NULL AND state='posted';
CREATE TABLE IF NOT EXISTS platform_finance.gl_close_voucher (
    voucher_id uuid PRIMARY KEY REFERENCES platform_finance.gl_voucher(id),
    period date NOT NULL REFERENCES platform_finance.gl_period(period),
    version integer NOT NULL CHECK(version>0)
);
CREATE TABLE IF NOT EXISTS platform_finance.gl_period_archive (
    period date NOT NULL REFERENCES platform_finance.gl_period(period),
    version integer NOT NULL CHECK(version>0),
    actor uuid NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT now(),
    net_profit numeric NOT NULL,
    voucher_ids uuid[] NOT NULL,
    digest text NOT NULL,
    payload text NOT NULL,
    PRIMARY KEY(period,version)
);
CREATE TABLE IF NOT EXISTS platform_finance.gl_period_event (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    period date NOT NULL,
    version integer NOT NULL,
    action text NOT NULL CHECK(action IN ('close','reopen')),
    actor uuid NOT NULL,
    reason text NOT NULL,
    voucher_ids uuid[] NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY(period,version) REFERENCES platform_finance.gl_period_archive(period,version),
    UNIQUE(period,version,action)
);
DROP TRIGGER IF EXISTS gl_period_archive_immutable ON platform_finance.gl_period_archive;
CREATE TABLE IF NOT EXISTS platform_finance.investor_package_release (
    period date NOT NULL,
    version text NOT NULL,
    archive_version integer NOT NULL,
    actor uuid NOT NULL,
    released_at timestamptz NOT NULL DEFAULT now(),
    payload text NOT NULL,
    PRIMARY KEY(period,version),
    FOREIGN KEY(period,archive_version) REFERENCES platform_finance.gl_period_archive(period,version)
);
DROP TRIGGER IF EXISTS investor_package_release_immutable ON platform_finance.investor_package_release;
ALTER TABLE platform_finance.investor_package_release ADD COLUMN IF NOT EXISTS scope text NOT NULL DEFAULT 'month';
CREATE TABLE IF NOT EXISTS platform_finance.investor_package_disclosure (
    period date NOT NULL, scope text NOT NULL, payload text NOT NULL, actor uuid NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now(), PRIMARY KEY(period,scope)
);
CREATE TRIGGER investor_package_release_immutable BEFORE UPDATE OR DELETE ON platform_finance.investor_package_release
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();
CREATE TRIGGER gl_period_archive_immutable BEFORE UPDATE OR DELETE ON platform_finance.gl_period_archive
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();
DROP TRIGGER IF EXISTS gl_period_event_immutable ON platform_finance.gl_period_event;
CREATE TRIGGER gl_period_event_immutable BEFORE UPDATE OR DELETE ON platform_finance.gl_period_event
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();
DROP TRIGGER IF EXISTS gl_close_voucher_immutable ON platform_finance.gl_close_voucher;
CREATE TRIGGER gl_close_voucher_immutable BEFORE UPDATE OR DELETE ON platform_finance.gl_close_voucher
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_fee_voucher_change();
CREATE TABLE IF NOT EXISTS platform_finance.gl_attachment (
    voucher_id uuid PRIMARY KEY REFERENCES platform_finance.gl_voucher(id),
    name text NOT NULL,
    mime text NOT NULL,
    content bytea NOT NULL CHECK (octet_length(content) BETWEEN 1 AND 2097152)
);
CREATE TABLE IF NOT EXISTS platform_finance.gl_evidence (
    voucher_id uuid NOT NULL REFERENCES platform_finance.gl_voucher(id),
    evidence_key uuid NOT NULL,
    name text NOT NULL,
    mime text NOT NULL,
    content bytea NOT NULL CHECK (octet_length(content) BETWEEN 1 AND 2097152),
    PRIMARY KEY(voucher_id,evidence_key)
);
ALTER TABLE platform_finance.gl_evidence ADD COLUMN IF NOT EXISTS scope_key uuid;

CREATE OR REPLACE FUNCTION platform_finance.prevent_posted_gl_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.state='posted' THEN
        RAISE EXCEPTION 'platform_gl_voucher_is_immutable' USING ERRCODE='23514';
    END IF;
    IF TG_OP='DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END;
$$;
DROP TRIGGER IF EXISTS platform_gl_voucher_immutable ON platform_finance.gl_voucher;
CREATE TRIGGER platform_gl_voucher_immutable BEFORE UPDATE OR DELETE ON platform_finance.gl_voucher
    FOR EACH ROW EXECUTE FUNCTION platform_finance.prevent_posted_gl_change();

CREATE OR REPLACE VIEW platform_finance.gl_posted_leg AS
SELECT v.id,v.posting_date,v.center_key,leg.account_code,leg.debit,leg.credit,leg.bank_account_id,leg.auxiliary
FROM platform_finance.gl_voucher v
CROSS JOIN LATERAL jsonb_to_recordset(v.lines) AS leg(account_code text,debit numeric,credit numeric,bank_account_id bigint,auxiliary text)
WHERE v.state='posted';

CREATE OR REPLACE VIEW platform_finance.gl_source_entry AS
SELECT 'fee'::text source_kind,'PFV-'||v.id source_number,v.posting_date,v.month_start,
    COALESCE(b.center_key,'unassigned') center_key,e.account_code,e.debit,e.credit,e.bank_account_id,
    '店铺 #'||v.shop_id auxiliary
FROM platform_finance.fee_entry e JOIN platform_finance.fee_voucher v ON v.id=e.VoucherId
LEFT JOIN LATERAL (
    SELECT center_key FROM platform_finance.fee_bill_center b
    WHERE b.shop_id=v.shop_id AND b.month_start=v.month_start
      AND b.campaign_id IS NOT DISTINCT FROM v.campaign_id
      AND (v.kind<>'bill' OR b.bill_id=v.id)
    ORDER BY b.bill_id DESC LIMIT 1
) b ON true
UNION ALL
SELECT 'expense','PFE-'||e.id,e.posting_date,date_trunc('month',e.posting_date)::date,
    COALESCE(e.district_id::text,CASE WHEN e.headquarters THEN 'hq' ELSE 'unassigned' END),
    l.code,l.debit,l.credit,CASE WHEN l.code='1002' THEN e.bank_account_id END,NULL::text
FROM platform_finance.operating_expense e
CROSS JOIN LATERAL (VALUES ('6602',e.amount,0::numeric),('1002',0::numeric,e.amount)) l(code,debit,credit)
UNION ALL
SELECT CASE WHEN EXISTS (SELECT 1 FROM platform_finance.gl_close_voucher c WHERE c.voucher_id=payment.id)
    THEN 'period-close' WHEN payment.settles_voucher IS NOT NULL AND EXISTS (
        SELECT 1 FROM platform_finance.gl_posted_leg linked
        WHERE linked.id=payment.id AND linked.account_code='2202' AND linked.debit>0)
    THEN 'payable-payment' ELSE 'manual' END,
    'PGV-'||leg.id,leg.posting_date,date_trunc('month',leg.posting_date)::date,
    leg.center_key,leg.account_code,leg.debit,leg.credit,leg.bank_account_id,leg.auxiliary
FROM platform_finance.gl_posted_leg leg
JOIN platform_finance.gl_voucher v ON v.id=leg.id
JOIN platform_finance.gl_voucher payment ON payment.id=COALESCE(v.reversed_voucher,v.id);

CREATE OR REPLACE VIEW platform_finance.journal_entry AS
SELECT center_key,month_start,posting_date,account_code,debit,credit FROM platform_finance.gl_source_entry;

CREATE OR REPLACE VIEW platform_finance.gl_opening_entry AS
SELECT o.opening_date,'PFO-'||o.revision source_number,leg.account_code,
    greatest(leg.balance,0) debit,greatest(-leg.balance,0) credit
FROM platform_finance.opening_record o
CROSS JOIN LATERAL (VALUES
    ('1001',o.cash),('1002',o.bank),('1122',o.receivable),('2202',-o.merchant_payable),
    ('1229',o.other_assets),('2249',-o.other_liabilities),('4000',-o.equity)
) leg(account_code,balance)
WHERE o.confirmed AND leg.balance<>0;

CREATE TABLE IF NOT EXISTS platform_finance.bank_statement (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    bank_id bigint NOT NULL REFERENCES platform_finance.bank_account(id),
    reference varchar(180) NOT NULL,
    value_date date NOT NULL,
    amount numeric(22,2) NOT NULL CHECK (amount<>0),
    actor uuid NOT NULL,
    imported_at timestamptz NOT NULL DEFAULT now(),
    voucher text,
    matched_by uuid,
    matched_at timestamptz,
    UNIQUE (bank_id,reference)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_platform_bank_statement_match
    ON platform_finance.bank_statement(bank_id,voucher,value_date,(amount>0)) WHERE voucher IS NOT NULL;
CREATE TABLE IF NOT EXISTS platform_finance.bank_statement_balance (
    bank_id bigint NOT NULL REFERENCES platform_finance.bank_account(id),
    month_start date NOT NULL,
    opening numeric(22,2) NOT NULL,
    closing numeric(22,2) NOT NULL,
    actor uuid NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY(bank_id,month_start)
);

CREATE TABLE IF NOT EXISTS platform_finance.bank_opening_allocation (
    revision bigint NOT NULL REFERENCES platform_finance.opening_record(revision),
    bank_id bigint NOT NULL REFERENCES platform_finance.bank_account(id),
    amount numeric(22,2) NOT NULL CHECK (amount > 0),
    actor uuid NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY(revision, bank_id)
);

CREATE TABLE IF NOT EXISTS platform_finance.funds_operation (
    voucher_id uuid PRIMARY KEY REFERENCES platform_finance.gl_voucher(id),
    kind text NOT NULL CHECK (kind IN ('advance-receipt','advance-payment','merchant-receipt','apply-receipt','apply-payment','merchant-settlement')),
    origin_id uuid REFERENCES platform_finance.gl_voucher(id),
    target_id uuid REFERENCES platform_finance.gl_voucher(id),
    CHECK ((kind IN ('advance-receipt','advance-payment','merchant-receipt') AND origin_id IS NULL AND target_id IS NULL)
        OR (kind IN ('apply-receipt','apply-payment') AND origin_id IS NOT NULL AND target_id IS NOT NULL AND origin_id<>target_id)
        OR (kind='merchant-settlement' AND origin_id IS NOT NULL AND target_id IS NULL))
);
CREATE INDEX IF NOT EXISTS ix_platform_funds_origin ON platform_finance.funds_operation(origin_id);
CREATE INDEX IF NOT EXISTS ix_platform_funds_target ON platform_finance.funds_operation(target_id);

CREATE TABLE IF NOT EXISTS platform_finance.period_adjustment (
    voucher_id uuid PRIMARY KEY REFERENCES platform_finance.gl_voucher(id),
    kind text NOT NULL CHECK(kind IN ('accrual','amortization','depreciation')),
    center_key text NOT NULL,
    period date NOT NULL,
    auxiliary text NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_platform_period_adjustment_scope
    ON platform_finance.period_adjustment(center_key,period,kind,auxiliary);

CREATE OR REPLACE FUNCTION platform_finance.guard_gl_source_period() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    booked date;
    target_period date;
    locked boolean;
BEGIN
    IF TG_TABLE_NAME IN ('bill_reversal','legacy_receipt_allocation') THEN
        SELECT posting_date INTO booked FROM platform_finance.fee_voucher WHERE id=NEW.voucher_id;
    ELSE
        booked := NEW.posting_date;
    END IF;
    IF booked IS NULL THEN RETURN NEW; END IF;
    target_period := date_trunc('month',booked::timestamp)::date;
    INSERT INTO platform_finance.gl_period(period) VALUES(target_period) ON CONFLICT DO NOTHING;
    SELECT closed INTO locked FROM platform_finance.gl_period WHERE period=target_period FOR SHARE;
    IF locked OR EXISTS (SELECT 1 FROM platform_finance.gl_period WHERE period>target_period AND closed) THEN
        RAISE EXCEPTION 'platform_gl_period_closed' USING ERRCODE='P2501';
    END IF;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS gl_source_period_guard ON platform_finance.gl_voucher;
CREATE TRIGGER gl_source_period_guard BEFORE INSERT OR UPDATE ON platform_finance.gl_voucher
    FOR EACH ROW EXECUTE FUNCTION platform_finance.guard_gl_source_period();
DROP TRIGGER IF EXISTS gl_source_period_guard ON platform_finance.fee_voucher;
CREATE TRIGGER gl_source_period_guard BEFORE INSERT ON platform_finance.fee_voucher
    FOR EACH ROW EXECUTE FUNCTION platform_finance.guard_gl_source_period();
DROP TRIGGER IF EXISTS gl_source_period_guard ON platform_finance.operating_expense;
CREATE TRIGGER gl_source_period_guard BEFORE INSERT ON platform_finance.operating_expense
    FOR EACH ROW EXECUTE FUNCTION platform_finance.guard_gl_source_period();
DROP TRIGGER IF EXISTS gl_source_period_guard ON platform_finance.bill_reversal;
CREATE TRIGGER gl_source_period_guard BEFORE INSERT ON platform_finance.bill_reversal
    FOR EACH ROW EXECUTE FUNCTION platform_finance.guard_gl_source_period();
DROP TRIGGER IF EXISTS gl_source_period_guard ON platform_finance.legacy_receipt_allocation;
CREATE TRIGGER gl_source_period_guard BEFORE INSERT ON platform_finance.legacy_receipt_allocation
    FOR EACH ROW EXECUTE FUNCTION platform_finance.guard_gl_source_period();
