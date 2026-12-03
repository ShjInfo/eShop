CREATE TABLE dbo.ShopListingDraft (
    DraftKey uuid PRIMARY KEY,
    TemplateCode text NOT NULL,
    TemplateVersion integer NOT NULL CHECK (TemplateVersion > 0),
    Title text NOT NULL,
    FieldValues jsonb NOT NULL CHECK (jsonb_typeof(FieldValues)='object'),
    Revision bigint NOT NULL DEFAULT 1 CHECK (Revision > 0),
    UpdatedAt timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE INDEX IX_ShopListingDraft_UpdatedAt ON dbo.ShopListingDraft(UpdatedAt DESC,DraftKey);
