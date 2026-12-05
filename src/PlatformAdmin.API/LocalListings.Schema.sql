CREATE SCHEMA IF NOT EXISTS local_commerce;

CREATE TABLE IF NOT EXISTS local_commerce.listing_authorization (
    id uuid PRIMARY KEY,
    person uuid NOT NULL,
    category text NOT NULL CHECK (category IN ('housing-offer','job-opening','recycling')),
    subject text NOT NULL,
    evidence_reference text NOT NULL,
    reviewed_by uuid NOT NULL CHECK (reviewed_by <> person),
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL CHECK (expires_at > created_at),
    revoked_at timestamptz,
    revoked_by uuid,
    CHECK ((revoked_at IS NULL) = (revoked_by IS NULL))
);

CREATE TABLE IF NOT EXISTS local_commerce.listing (
    id uuid PRIMARY KEY,
    publisher uuid NOT NULL,
    request_id uuid NOT NULL,
    category text NOT NULL CHECK (category IN ('housing-offer','housing-wanted','job-opening','job-wanted','used-goods','recycling')),
    region text NOT NULL CHECK (region ~ '^[0-9]{6}$'),
    title text NOT NULL,
    description text NOT NULL,
    detail jsonb NOT NULL,
    authorization_id uuid REFERENCES local_commerce.listing_authorization(id),
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL CHECK (expires_at > created_at),
    withdrawn_at timestamptz,
    UNIQUE (publisher, request_id)
);

CREATE INDEX IF NOT EXISTS ix_local_listing_public
    ON local_commerce.listing (region, category, created_at DESC, id DESC) WHERE withdrawn_at IS NULL;

CREATE INDEX IF NOT EXISTS ix_local_listing_publisher
    ON local_commerce.listing (publisher, created_at DESC, id DESC);

ALTER TABLE local_commerce.listing ADD COLUMN IF NOT EXISTS publisher_subject text;
