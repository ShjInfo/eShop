ALTER TABLE dbo.StorePickup ADD COLUMN RefundRequestedAt timestamptz;

CREATE TABLE dbo.HostedRefundSubmission (
    RefundKey uuid PRIMARY KEY,
    AcceptedAt timestamptz NOT NULL DEFAULT clock_timestamp()
);
