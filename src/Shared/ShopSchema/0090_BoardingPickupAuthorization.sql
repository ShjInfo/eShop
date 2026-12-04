CREATE TABLE dbo.OccasionBoardingPickupAuthorization (
    AuthorizationKey uuid PRIMARY KEY,
    OrderId bigint NOT NULL REFERENCES dbo.OccasionBoardingCustody(OrderId),
    DelegatePersonId uuid NOT NULL,
    AuthorizedAt timestamptz NOT NULL,
    AuthorizedUntil timestamptz NOT NULL CHECK (AuthorizedUntil > AuthorizedAt),
    RevokedAt timestamptz CHECK (RevokedAt >= AuthorizedAt),
    UNIQUE (OrderId, AuthorizationKey)
);

CREATE UNIQUE INDEX IX_OccasionBoardingPickupAuthorization_Active
    ON dbo.OccasionBoardingPickupAuthorization(OrderId) WHERE RevokedAt IS NULL;

ALTER TABLE dbo.OccasionBoardingCustody
    ADD COLUMN ReturnPickupAuthorizationKey uuid,
    ADD COLUMN ReturnConfirmedBy uuid,
    ADD FOREIGN KEY (OrderId,ReturnPickupAuthorizationKey)
        REFERENCES dbo.OccasionBoardingPickupAuthorization(OrderId,AuthorizationKey),
    ADD CHECK (ReturnPickupAuthorizationKey IS NULL OR ReturnKey IS NOT NULL),
    ADD CHECK (ReturnConfirmedBy IS NULL OR ReturnConfirmedAt IS NOT NULL);
