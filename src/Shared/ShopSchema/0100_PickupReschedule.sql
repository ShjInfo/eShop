ALTER TABLE dbo.StorePickup ADD COLUMN ScheduledStartsAt timestamptz;
ALTER TABLE dbo.OccasionOrder ADD COLUMN PickupDueAt timestamptz;

CREATE TABLE dbo.PickupReschedule (
    ChangeKey uuid PRIMARY KEY,
    OrderId bigint NOT NULL REFERENCES dbo.ShopOrder(Id),
    PreviousStartsAt timestamptz NOT NULL,
    PreviousEndsAt timestamptz NOT NULL,
    StartsAt timestamptz NOT NULL,
    EndsAt timestamptz NOT NULL,
    ProposedBy uuid NOT NULL,
    ProposedAt timestamptz NOT NULL DEFAULT clock_timestamp(),
    Accepted boolean,
    DecidedBy uuid,
    DecidedAt timestamptz,
    CHECK (PreviousStartsAt < PreviousEndsAt AND StartsAt < EndsAt),
    CHECK ((Accepted IS NULL AND DecidedBy IS NULL AND DecidedAt IS NULL) OR
        (Accepted IS NOT NULL AND DecidedBy IS NOT NULL AND DecidedAt IS NOT NULL))
);
CREATE INDEX PickupReschedule_Order ON dbo.PickupReschedule(OrderId, ProposedAt DESC);
CREATE UNIQUE INDEX PickupReschedule_Pending ON dbo.PickupReschedule(OrderId) WHERE Accepted IS NULL;
