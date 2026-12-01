CREATE TABLE IF NOT EXISTS dbo.shop_business_hours (
    shop_id integer PRIMARY KEY REFERENCES dbo.shop(id),
    document jsonb NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    updated_by text NOT NULL,
    updated_on_utc timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS dbo.shop_business_hours_audit (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    shop_id integer NOT NULL REFERENCES dbo.shop(id),
    revision bigint NOT NULL,
    document jsonb NOT NULL,
    actor text NOT NULL,
    changed_on_utc timestamptz NOT NULL DEFAULT now(),
    UNIQUE(shop_id, revision)
);
