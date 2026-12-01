CREATE TABLE IF NOT EXISTS dbo.shop_design_draft (
    shop_id integer NOT NULL REFERENCES dbo.shop(id),id uuid NOT NULL,actor uuid NOT NULL,
    kind text NOT NULL,product_id integer NOT NULL,brief text NOT NULL,request_hash text NOT NULL,
    state text NOT NULL,message text,created_at timestamptz NOT NULL DEFAULT now(),updated_at timestamptz NOT NULL DEFAULT now(),
    rules_version text NOT NULL,rules_hash text NOT NULL,context_hash text NOT NULL,facts_hash text NOT NULL,snapshot text NOT NULL,
    provider text NOT NULL,model text NOT NULL,price_version text NOT NULL,
    reserved_cost numeric(24,12) NOT NULL,actual_cost numeric(24,12),image_count integer,
    image bytea,mime_type text,provider_usage jsonb,
    PRIMARY KEY(shop_id,id),CHECK(kind IN('product','logo','promotion','leaflet')),
    CHECK(state IN('Queued','Running','Ready','Failed','NeedsReconciliation')),
    CHECK(image IS NULL OR octet_length(image)<=4194304),CHECK(reserved_cost>=0)
);
