ALTER TABLE dbo.OccasionQuote DROP CONSTRAINT occasionquote_category_check;
ALTER TABLE dbo.OccasionQuote ADD CHECK (Category IN ('S15','S16','S17','S18','S29','S30','S31','S32'));
ALTER TABLE dbo.OccasionQuote
    ADD COLUMN DraftKey uuid REFERENCES dbo.ShopListingDraft(DraftKey),
    ADD COLUMN DraftRevision bigint,
    ADD COLUMN ParentItemId bigint REFERENCES dbo.OccasionOrderLine(OrderItemId),
    ADD COLUMN DeclinedAt timestamptz,
    ADD CHECK ((DraftKey IS NULL)=(DraftRevision IS NULL)),
    ADD CHECK (ParentItemId IS NULL OR Category IN ('S29','S32'));
CREATE UNIQUE INDEX IX_OccasionSampleSupplement ON dbo.OccasionQuote(ParentItemId) WHERE ParentItemId IS NOT NULL;

CREATE TABLE dbo.OccasionServiceHandoff (
    OrderItemId bigint PRIMARY KEY REFERENCES dbo.OccasionOrderLine(OrderItemId),
    HandoffKey uuid NOT NULL UNIQUE,
    Label text NOT NULL,
    ConditionNote text NOT NULL,
    HandoffAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    ConfirmedAt timestamptz,
    WorkKey uuid UNIQUE,
    WorkNote text,
    WorkedAt timestamptz,
    PostedAt timestamptz
);
CREATE UNIQUE INDEX IX_OccasionServiceHandoff_Label ON dbo.OccasionServiceHandoff(lower(Label));

ALTER TABLE dbo.OccasionRefund DROP CONSTRAINT occasionrefund_disputeid_key;
CREATE INDEX IX_OccasionRefund_Dispute ON dbo.OccasionRefund(DisputeId) WHERE DisputeId IS NOT NULL;
