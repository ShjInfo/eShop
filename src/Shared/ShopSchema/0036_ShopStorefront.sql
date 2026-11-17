CREATE TABLE dbo.ShopStorefront(
    Id int PRIMARY KEY CHECK(Id=1) REFERENCES dbo.ShopInstance(Id),
    Revision uuid NOT NULL,
    LogoKey uuid REFERENCES dbo.ImageAsset(ImageKey),
    CoverKey uuid REFERENCES dbo.ImageAsset(ImageKey),
    Announcement varchar(200),
    FeaturedProductIds int[] NOT NULL DEFAULT '{}'
        CHECK(cardinality(FeaturedProductIds)<=6),
    ThemeColor varchar(7),
    Hidden boolean NOT NULL DEFAULT false,
    ModerationReason varchar(500)
);
