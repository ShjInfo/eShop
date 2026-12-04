ALTER TABLE dbo.OccasionQuote
    DROP CONSTRAINT occasionquote_category_check,
    ADD CONSTRAINT occasionquote_category_check CHECK (Category IN ('S15','S16','S17','S18','S19','S20','S21','S23','S24','S29','S30','S31','S32'));

CREATE TABLE dbo.OccasionGardenReschedule (
    ChangeKey uuid PRIMARY KEY,
    OrderItemId bigint NOT NULL REFERENCES dbo.OccasionOrderLine(OrderItemId),
    PreviousStartsAt timestamptz NOT NULL,
    PreviousEndsAt timestamptz NOT NULL,
    StartsAt timestamptz NOT NULL,
    EndsAt timestamptz NOT NULL,
    ProposedBy uuid NOT NULL,
    ProposedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    Accepted boolean,
    DecidedBy uuid,
    DecidedAt timestamptz,
    CHECK (PreviousEndsAt>PreviousStartsAt AND EndsAt>StartsAt),
    CHECK (EndsAt-StartsAt=PreviousEndsAt-PreviousStartsAt),
    CHECK ((Accepted IS NULL)=(DecidedAt IS NULL) AND (Accepted IS NULL)=(DecidedBy IS NULL))
);
CREATE UNIQUE INDEX UX_OccasionGardenReschedule_Pending ON dbo.OccasionGardenReschedule(OrderItemId) WHERE Accepted IS NULL;
