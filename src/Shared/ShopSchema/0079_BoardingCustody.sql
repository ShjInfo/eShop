ALTER TABLE dbo.OccasionQuote
    DROP CONSTRAINT occasionquote_category_check,
    ADD CONSTRAINT occasionquote_category_check CHECK (Category IN ('S15','S16','S17','S18','S19','S20','S21','S23','S24','S26','S27','S29','S30','S31','S32'));

CREATE TABLE dbo.OccasionBoardingCustody (
    OrderId bigint PRIMARY KEY REFERENCES dbo.OccasionOrder(OrderId),
    AuthorizationKey uuid NOT NULL UNIQUE,
    PetKey uuid NOT NULL,
    Scope text NOT NULL,
    AuthorizedUntil timestamptz NOT NULL,
    AuthorizedAt timestamptz NOT NULL,
    IntakeKey uuid UNIQUE,
    IntakeCondition text,
    IntakeEvidenceKey uuid,
    IntakeOfferedAt timestamptz,
    IntakeConfirmedAt timestamptz,
    ReturnKey uuid UNIQUE,
    ReturnCondition text,
    ReturnEvidenceKey uuid,
    ReturnOfferedAt timestamptz,
    ReturnConfirmedAt timestamptz,
    CHECK ((IntakeKey IS NULL)=(IntakeOfferedAt IS NULL) AND (IntakeKey IS NULL)=(IntakeEvidenceKey IS NULL)
        AND (IntakeKey IS NULL)=(IntakeCondition IS NULL)),
    CHECK (IntakeConfirmedAt IS NULL OR IntakeConfirmedAt>=IntakeOfferedAt AND IntakeKey IS NOT NULL),
    CHECK ((ReturnKey IS NULL)=(ReturnOfferedAt IS NULL) AND (ReturnKey IS NULL)=(ReturnEvidenceKey IS NULL)
        AND (ReturnKey IS NULL)=(ReturnCondition IS NULL)),
    CHECK (ReturnKey IS NULL OR IntakeConfirmedAt IS NOT NULL AND ReturnOfferedAt>=IntakeConfirmedAt
        AND ReturnEvidenceKey<>IntakeEvidenceKey),
    CHECK (ReturnConfirmedAt IS NULL OR ReturnConfirmedAt>=ReturnOfferedAt AND ReturnKey IS NOT NULL)
);
