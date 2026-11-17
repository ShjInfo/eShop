CREATE TABLE dbo.PaymentWebhookEvent (
    EventId uuid PRIMARY KEY,
    Fingerprint bytea NOT NULL,
    ResultJson jsonb
);

CREATE TABLE dbo.PaymentWebhookNonce (
    Nonce text PRIMARY KEY,
    ExpiresAt timestamptz NOT NULL
);

CREATE INDEX IX_PaymentWebhookNonce_ExpiresAt ON dbo.PaymentWebhookNonce (ExpiresAt);
