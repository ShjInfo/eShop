CREATE TABLE dbo.ShopListingGallery (
    ScopeKey text PRIMARY KEY,
    Revision bigint NOT NULL CHECK (Revision > 0),
    PrimaryImageKey uuid
);

CREATE TABLE dbo.ShopListingGalleryAsset (
    ImageKey uuid PRIMARY KEY,
    MimeType text NOT NULL CHECK (MimeType IN ('image/jpeg','image/png','image/webp','image/gif','image/bmp')),
    Content bytea NOT NULL CHECK (octet_length(Content) BETWEEN 1 AND 10485760)
);

CREATE TABLE dbo.ShopListingGalleryItem (
    ScopeKey text NOT NULL REFERENCES dbo.ShopListingGallery(ScopeKey) ON DELETE CASCADE,
    ImageKey uuid NOT NULL REFERENCES dbo.ShopListingGalleryAsset(ImageKey),
    DisplayOrder int NOT NULL CHECK (DisplayOrder BETWEEN 0 AND 19),
    PRIMARY KEY(ScopeKey, ImageKey)
);

CREATE INDEX IX_ShopListingGalleryItem_ImageKey ON dbo.ShopListingGalleryItem(ImageKey);
