ALTER TABLE dbo.OccasionQuote
    DROP CONSTRAINT occasionquote_category_check,
    ADD CONSTRAINT occasionquote_category_check CHECK (Category IN ('G08','S15','S16','S17','S18','S19','S20','S21','S23','S24','S26','S27','S29','S30','S31','S32'));

CREATE TABLE dbo.OccasionHotDish (
    OrderId bigint PRIMARY KEY REFERENCES dbo.OccasionOrder(OrderId),
    ChangeKey uuid UNIQUE,
    Replacement text,
    ReplacementTerms text,
    ChangeApprovedAt timestamptz,
    ReadyKey uuid UNIQUE,
    ReadyAt timestamptz,
    PickedUpAt timestamptz,
    CHECK ((ChangeKey IS NULL)=(Replacement IS NULL) AND (ChangeKey IS NULL)=(ReplacementTerms IS NULL)),
    CHECK (ChangeApprovedAt IS NULL OR ChangeKey IS NOT NULL),
    CHECK ((ReadyAt IS NULL)=(ReadyKey IS NULL)),
    CHECK (ReadyAt IS NULL OR ChangeKey IS NULL OR ChangeApprovedAt IS NOT NULL),
    CHECK (PickedUpAt IS NULL OR ReadyAt IS NOT NULL AND PickedUpAt>=ReadyAt)
);
