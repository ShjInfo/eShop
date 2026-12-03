UPDATE dbo.ShopListingDraft
SET TemplateVersion = 2
WHERE TemplateVersion = 1 AND TemplateCode ~ '^S(0[1-9]|1[0-8])$';
