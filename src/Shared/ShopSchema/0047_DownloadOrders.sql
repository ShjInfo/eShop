CREATE TABLE dbo.DownloadOfferVersion (
    VersionId uuid PRIMARY KEY,
    OfferId uuid NOT NULL,
    Category varchar(24) NOT NULL CHECK (Category IN ('template','learning','design','software')),
    Name varchar(160) NOT NULL,
    UnitPrice numeric(18,2) NOT NULL CHECK (UnitPrice > 0),
    FileName varchar(160) NOT NULL,
    FileDigest char(64) NOT NULL,
    Body bytea NOT NULL CHECK (octet_length(Body) BETWEEN 1 AND 2097152),
    LicenseTerms varchar(1500) NOT NULL,
    PlatformName varchar(80),
    DownloadDays int NOT NULL CHECK (DownloadDays BETWEEN 1 AND 365),
    DownloadLimit int NOT NULL CHECK (DownloadLimit BETWEEN 1 AND 100),
    Published boolean NOT NULL,
    CreatedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    CHECK (Category <> 'software' OR PlatformName IS NOT NULL)
);
CREATE UNIQUE INDEX UX_DownloadOffer_Published ON dbo.DownloadOfferVersion(OfferId) WHERE Published;

CREATE TABLE dbo.DownloadOrder (
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    VersionId uuid NOT NULL REFERENCES dbo.DownloadOfferVersion(VersionId),
    DownloadCount int NOT NULL DEFAULT 0 CHECK (DownloadCount >= 0),
    RefundKey uuid UNIQUE,
    RefundAmount numeric(18,2) CHECK (RefundAmount > 0),
    NextRefundAttempt timestamptz,
    CHECK ((RefundKey IS NULL)=(RefundAmount IS NULL) AND (RefundKey IS NULL)=(NextRefundAttempt IS NULL))
);

CREATE TABLE dbo.DownloadAccess (
    Id uuid PRIMARY KEY,
    OrderId bigint NOT NULL REFERENCES dbo.DownloadOrder(OrderId),
    Buyer uuid NOT NULL,
    OccurredOnUtc timestamptz NOT NULL DEFAULT clock_timestamp()
);
