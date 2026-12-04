ALTER TABLE dbo.OccasionQuote ADD COLUMN BoardingPhotoRequired boolean NOT NULL DEFAULT false;
ALTER TABLE dbo.OccasionQuote ALTER COLUMN BoardingPhotoRequired SET DEFAULT true;

CREATE TABLE dbo.OccasionBoardingTransferPhoto (
    TransferKey uuid PRIMARY KEY,
    OrderId bigint NOT NULL REFERENCES dbo.OccasionBoardingCustody(OrderId),
    Phase text NOT NULL CHECK (Phase IN ('intake','return')),
    PhotoKey uuid NOT NULL UNIQUE,
    MediaType text NOT NULL CHECK (MediaType IN ('image/jpeg','image/png')),
    ProtectedContent bytea NOT NULL,
    Digest text NOT NULL,
    AddedBy uuid NOT NULL,
    AddedAt timestamptz NOT NULL
);
