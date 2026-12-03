CREATE TABLE dbo.ShopListingServiceAgreement (
    ScopeKey text PRIMARY KEY,
    Title text NOT NULL CHECK (length(Title) BETWEEN 1 AND 120),
    Body text NOT NULL CHECK (length(Body) BETWEEN 1 AND 6000),
    Revision bigint NOT NULL CHECK (Revision > 0)
);
