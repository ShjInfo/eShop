-- Apply only to the isolated rental acceptance database.
CREATE TABLE IF NOT EXISTS rental_sandbox_order (
    id uuid PRIMARY KEY,
    version bigint NOT NULL CHECK (version > 0),
    payload jsonb NOT NULL
);

CREATE TABLE IF NOT EXISTS rental_sandbox_attachment (
    order_id uuid NOT NULL REFERENCES rental_sandbox_order(id),
    id uuid NOT NULL,
    content bytea NOT NULL CHECK (octet_length(content) > 0),
    PRIMARY KEY (order_id, id)
);
