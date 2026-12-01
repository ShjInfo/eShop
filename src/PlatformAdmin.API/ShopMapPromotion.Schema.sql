CREATE TABLE IF NOT EXISTS dbo.shop_map_promotion (
    shop_id integer PRIMARY KEY REFERENCES dbo.shop(id),
    document jsonb NOT NULL,
    revision bigint NOT NULL CHECK(revision > 0),
    updated_by text NOT NULL,
    updated_on_utc timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS dbo.shop_map_promotion_audit (
    shop_id integer NOT NULL REFERENCES dbo.shop(id),
    revision bigint NOT NULL,
    document jsonb NOT NULL,
    actor text NOT NULL,
    changed_on_utc timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY(shop_id,revision)
);
CREATE TABLE IF NOT EXISTS dbo.shop_map_promotion_slot (
    shop_id integer NOT NULL REFERENCES dbo.shop(id),
    starts_at timestamptz NOT NULL,
    ends_at timestamptz NOT NULL,
    interval_days integer NOT NULL,
    district_id uuid,
    policy_version bigint NOT NULL,
    PRIMARY KEY(shop_id,starts_at),
    CHECK(ends_at>starts_at)
);
CREATE TABLE IF NOT EXISTS dbo.shop_map_promotion_moderation (
    shop_id integer PRIMARY KEY REFERENCES dbo.shop(id),
    suppressed boolean NOT NULL,
    reason text NOT NULL CHECK(length(reason) BETWEEN 1 AND 500),
    district_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    updated_on_utc timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS dbo.shop_card_style (
    shop_id integer PRIMARY KEY REFERENCES dbo.shop(id),
    template_id text NOT NULL DEFAULT 'plain-white',
    revision bigint NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS dbo.shop_card_style_audit (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    shop_id integer NOT NULL REFERENCES dbo.shop(id),
    template_id text NOT NULL,
    revision bigint NOT NULL,
    actor_id uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);
