ALTER TABLE dbo.OccasionQuote ADD COLUMN AuthorizationUntil timestamptz,
    ADD CHECK (AuthorizationUntil IS NULL OR Category='S20' AND AuthorizationUntil>=DueAt);

CREATE TABLE dbo.OccasionDelegationFile (
    OrderId bigint NOT NULL REFERENCES dbo.OccasionOrder(OrderId),
    Kind text NOT NULL CHECK (Kind IN ('material','receipt')),
    FileKey uuid NOT NULL UNIQUE,
    MediaType text NOT NULL CHECK (MediaType IN ('application/pdf','text/plain')),
    ProtectedContent bytea NOT NULL,
    AddedBy uuid NOT NULL,
    AddedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (OrderId,Kind)
);
