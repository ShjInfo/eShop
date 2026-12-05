-- Apply after rental-sandbox.sql in the isolated rental database.
CREATE TABLE IF NOT EXISTS rental_order_ledger (
    order_id uuid NOT NULL REFERENCES rental_sandbox_order(id),
    shop_id integer NOT NULL CHECK (shop_id > 0),
    kind text NOT NULL CHECK (kind IN ('rent_received','deposit_received','deposit_frozen','witness_confirmed',
        'captain_reviewed','refund_authorized','refund_received')),
    receipt_number text NOT NULL,
    related_receipt text,
    amount_cents integer CHECK (amount_cents > 0),
    deposit_applied_cents integer CHECK (deposit_applied_cents >= 0),
    payment_id uuid NOT NULL,
    refund_id uuid,
    event_id uuid,
    event_digest text,
    agreement_id uuid,
    actor text,
    recorded_at timestamptz NOT NULL,
    PRIMARY KEY (order_id, kind),
    UNIQUE (order_id, receipt_number),
    CHECK ((kind = 'witness_confirmed') = (amount_cents IS NULL)),
    CHECK ((kind IN ('refund_authorized','refund_received')) = (refund_id IS NOT NULL)),
    CHECK ((kind IN ('rent_received','deposit_received','refund_received')) = (event_id IS NOT NULL)),
    CHECK ((event_id IS NULL) = (event_digest IS NULL))
);
