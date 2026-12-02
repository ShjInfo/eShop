CREATE SCHEMA IF NOT EXISTS billing;
CREATE TABLE IF NOT EXISTS billing.ai_usage (
    shop_id integer NOT NULL REFERENCES dbo.Shop(id),request_id uuid NOT NULL,actor uuid NOT NULL,
    request_hash text NOT NULL,context_hash text NOT NULL,field_key text NOT NULL,
    provider text NOT NULL,model text NOT NULL,rules_version text NOT NULL,price_version text NOT NULL,
    input_rate numeric(24,12) NOT NULL,cache_rate numeric(24,12) NOT NULL,output_rate numeric(24,12) NOT NULL,
    state text NOT NULL CHECK(state IN('Pending','Completed','InvalidResponse','NeedsReconciliation')),
    input_tokens bigint,cached_input_tokens bigint,output_tokens bigint,
    estimated_cost numeric(24,12),reserved_cost numeric(24,12) NOT NULL CHECK(reserved_cost>=0),
    shop_charge numeric(24,12) NOT NULL DEFAULT 0 CHECK(shop_charge=0),
    response_json jsonb,created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY(shop_id,request_id),
    CHECK(input_tokens IS NULL OR input_tokens>=0),CHECK(output_tokens IS NULL OR output_tokens>=0),
    CHECK(cached_input_tokens IS NULL OR (cached_input_tokens>=0 AND cached_input_tokens<=input_tokens))
);
CREATE INDEX IF NOT EXISTS ix_ai_usage_month ON billing.ai_usage(created_at,shop_id);
ALTER TABLE billing.ai_usage ADD COLUMN IF NOT EXISTS rules_hash text;

-- Headquarters uses its own usage ledger without a fictitious shop or shop foreign key.
CREATE TABLE IF NOT EXISTS billing.headquarters_voucher_ai_usage (
    LIKE billing.ai_usage INCLUDING DEFAULTS INCLUDING CONSTRAINTS INCLUDING INDEXES,
    CHECK (shop_id = 0)
);

-- Personal guidance stores usage/audit metadata, never a personal ledger, photo or raw bank SMS.
CREATE TABLE IF NOT EXISTS billing.personal_ledger_ai_usage (
    actor uuid NOT NULL, request_id uuid NOT NULL, request_hash text NOT NULL, context_hash text NOT NULL,
    scene text NOT NULL, rules_version text NOT NULL, rules_hash text NOT NULL,
    provider text NOT NULL, model text NOT NULL, price_version text NOT NULL,
    input_rate numeric(24,12) NOT NULL, cache_rate numeric(24,12) NOT NULL, output_rate numeric(24,12) NOT NULL,
    state text NOT NULL CHECK(state IN('Pending','Completed','InvalidResponse','NeedsReconciliation')),
    input_tokens bigint, cached_input_tokens bigint, output_tokens bigint,
    estimated_cost numeric(24,12), reserved_cost numeric(24,12) NOT NULL CHECK(reserved_cost>=0),
    response_json jsonb, created_at timestamptz NOT NULL DEFAULT now(), PRIMARY KEY(actor,request_id),
    CHECK(input_tokens IS NULL OR input_tokens>=0), CHECK(output_tokens IS NULL OR output_tokens>=0),
    CHECK(cached_input_tokens IS NULL OR (cached_input_tokens>=0 AND cached_input_tokens<=input_tokens))
);
CREATE INDEX IF NOT EXISTS ix_personal_ledger_ai_month ON billing.personal_ledger_ai_usage(created_at,actor);
