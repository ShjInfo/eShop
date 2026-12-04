ALTER TABLE dbo.OccasionQuote ADD COLUMN InspectionPhotoRequired boolean NOT NULL DEFAULT false,
    ADD CHECK (NOT InspectionPhotoRequired OR Category='S23');

CREATE TABLE dbo.OccasionInspectionPhoto (
    OrderItemId bigint PRIMARY KEY REFERENCES dbo.OccasionOrderLine(OrderItemId),
    PhotoKey uuid NOT NULL UNIQUE,
    MediaType text NOT NULL CHECK (MediaType IN ('image/jpeg','image/png')),
    ProtectedContent bytea NOT NULL,
    Digest text NOT NULL CHECK (length(Digest)=64),
    AddedBy uuid NOT NULL,
    AddedAt timestamptz NOT NULL DEFAULT clock_timestamp()
);
