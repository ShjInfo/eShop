-- NULL retains the previous ordered product-main-image configuration.
ALTER TABLE dbo.ShopStorefront ADD COLUMN IF NOT EXISTS FeaturedImages jsonb;
ALTER TABLE dbo.ShopStorefront ADD CONSTRAINT CK_StorefrontFeaturedImages
    CHECK (FeaturedImages IS NULL OR (jsonb_typeof(FeaturedImages)='array' AND jsonb_array_length(FeaturedImages)<=6));
