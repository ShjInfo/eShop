CREATE SCHEMA IF NOT EXISTS billing;

CREATE TABLE IF NOT EXISTS billing.quota_plan (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code text NOT NULL,
    name text NOT NULL,
    metric text NOT NULL CHECK (metric IN ('nearby', 'export')),
    free_limit bigint NOT NULL CHECK (free_limit >= 0),
    overage_enabled boolean NOT NULL,
    overage_unit_price numeric(20,8) NOT NULL CHECK (overage_unit_price >= 0),
    currency text NOT NULL CHECK (currency = 'CNY'),
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (code, metric)
);
INSERT INTO billing.quota_plan (code,name,metric,free_limit,overage_enabled,overage_unit_price,currency)
VALUES ('free','免费','nearby',10000,false,0,'CNY'), ('free','免费','export',10,false,0,'CNY'),
       ('growth','成长','nearby',100000,true,0.005,'CNY'), ('growth','成长','export',10,false,0,'CNY')
ON CONFLICT (code,metric) DO NOTHING;

CREATE TABLE IF NOT EXISTS billing.shop_plan (
    shop_id integer PRIMARY KEY REFERENCES dbo.shop(id),
    plan_code text NOT NULL,
    overage_override boolean,
    effective_from date NOT NULL,
    updated_by text NOT NULL,
    updated_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS billing.usage_counter (
    subject_type text NOT NULL CHECK (subject_type IN ('shop','user')),
    subject_id text NOT NULL,
    metric text NOT NULL,
    period_start date NOT NULL,
    count bigint NOT NULL CHECK (count >= 0),
    overage_count bigint NOT NULL CHECK (overage_count >= 0),
    PRIMARY KEY (subject_type,subject_id,metric,period_start)
);
CREATE TABLE IF NOT EXISTS billing.usage_event (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    subject_type text NOT NULL,
    subject_id text NOT NULL,
    metric text NOT NULL,
    period_start date NOT NULL,
    kind text NOT NULL CHECK (kind IN ('allow','overage','reject')),
    path text NOT NULL,
    actor text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    unit_price numeric(20,8) NOT NULL,
    currency text NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_billing_event_subject ON billing.usage_event(subject_type,subject_id,period_start,id DESC);
CREATE INDEX IF NOT EXISTS ix_billing_event_close ON billing.usage_event(period_start,subject_type,subject_id,metric) WHERE kind='overage';

CREATE TABLE IF NOT EXISTS billing.quota_admin_audit (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    actor text NOT NULL,
    action text NOT NULL,
    shop_id integer REFERENCES dbo.shop(id),
    before_state jsonb,
    after_state jsonb,
    reason text NOT NULL CHECK (length(trim(reason)) BETWEEN 1 AND 500),
    created_at timestamptz NOT NULL DEFAULT now()
);

-- Immutable charge inputs are stored in usage_event. Closing a month is independent of current prices.
CREATE TABLE IF NOT EXISTS billing.overage_receivable (
    subject_type text NOT NULL,
    subject_id text NOT NULL,
    metric text NOT NULL,
    period_start date NOT NULL,
    currency text NOT NULL,
    quantity bigint NOT NULL,
    amount numeric(20,2) NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (subject_type,subject_id,metric,period_start,currency)
);
