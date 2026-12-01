CREATE TABLE IF NOT EXISTS dbo.ShopDesignPublication (
    Id uuid PRIMARY KEY, Kind text NOT NULL, ProductId integer NOT NULL DEFAULT 0,
    Image bytea NOT NULL, MimeType text NOT NULL, Snapshot text NOT NULL, CreatedAt timestamptz NOT NULL DEFAULT now(),
    CHECK(Kind IN ('product','logo','promotion','leaflet')),CHECK(octet_length(Image) BETWEEN 1 AND 4194304)
);
CREATE TABLE IF NOT EXISTS dbo.ShopDesignActive (
    Kind text NOT NULL, ProductId integer NOT NULL DEFAULT 0,
    Revision uuid NOT NULL, ImageId uuid REFERENCES dbo.ShopDesignPublication(Id),
    PRIMARY KEY(Kind,ProductId)
);
