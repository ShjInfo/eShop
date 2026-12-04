CREATE TABLE IF NOT EXISTS dbo.ListingLibraryCategory (
    Code varchar(24) PRIMARY KEY,
    Family varchar(24) NOT NULL,
    DisplayOrder integer NOT NULL
);
CREATE TABLE IF NOT EXISTS dbo.ListingLibraryVersion (
    Code varchar(24) NOT NULL REFERENCES dbo.ListingLibraryCategory(Code),
    Version integer NOT NULL CHECK (Version > 0),
    Definition jsonb NOT NULL,
    Status varchar(10) NOT NULL CHECK (Status IN ('Draft','Review','Published','Retired')),
    Revision bigint NOT NULL DEFAULT 1 CHECK (Revision > 0),
    ShopIds integer[] NOT NULL DEFAULT '{}',
    Digest char(64) NOT NULL,
    PRIMARY KEY (Code,Version)
);
CREATE TABLE IF NOT EXISTS dbo.ListingLibraryImage (
    ImageKey uuid PRIMARY KEY,
    Name varchar(120) NOT NULL,
    MimeType varchar(32) NOT NULL,
    Content bytea NOT NULL,
    Digest char(64) NOT NULL,
    LegacyUrl text
);
CREATE TABLE IF NOT EXISTS dbo.ListingLibraryVersionImage (
    Code varchar(24) NOT NULL,
    Version integer NOT NULL,
    ImageKey uuid NOT NULL REFERENCES dbo.ListingLibraryImage(ImageKey),
    Ordinal integer NOT NULL CHECK (Ordinal >= 0),
    PRIMARY KEY (Code,Version,ImageKey),
    UNIQUE (Code,Version,Ordinal),
    FOREIGN KEY (Code,Version) REFERENCES dbo.ListingLibraryVersion(Code,Version)
);
CREATE TABLE IF NOT EXISTS dbo.ListingLibraryAudit (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    Code varchar(24) NOT NULL,
    Version integer NOT NULL,
    Revision bigint NOT NULL,
    Actor uuid NOT NULL,
    Action varchar(16) NOT NULL,
    Reason varchar(500),
    Digest char(64) NOT NULL,
    OccurredAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    FOREIGN KEY (Code,Version) REFERENCES dbo.ListingLibraryVersion(Code,Version)
);
