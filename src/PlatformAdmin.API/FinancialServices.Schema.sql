CREATE TABLE IF NOT EXISTS dbo.FinancialAdvisor(
    PersonId uuid PRIMARY KEY, Name varchar(80) NOT NULL, Specialty varchar(200) NOT NULL,
    Active boolean NOT NULL, UpdatedBy uuid NOT NULL, UpdatedAt timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP);
CREATE TABLE IF NOT EXISTS dbo.FinancialServiceCase(
    Id uuid PRIMARY KEY, ShopId int NOT NULL, OwnerId uuid NOT NULL, Payload jsonb NOT NULL);
CREATE INDEX IF NOT EXISTS IX_FinancialServiceCase_Shop ON dbo.FinancialServiceCase(ShopId);
CREATE TABLE IF NOT EXISTS dbo.FinancialServiceAudit(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, CaseId uuid, ActorId uuid NOT NULL,
    Action varchar(30) NOT NULL, Payload jsonb NOT NULL, CreatedAt timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP);
CREATE TABLE IF NOT EXISTS dbo.VoucherCorrectionAudit(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, ShopId int NOT NULL, CorrectionKey uuid NOT NULL,
    Version bigint NOT NULL, Phase varchar(16) NOT NULL, ActorId uuid NOT NULL, Action varchar(30) NOT NULL,
    Payload jsonb NOT NULL, CreatedAt timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(ShopId,CorrectionKey,Version,Phase));
CREATE TABLE IF NOT EXISTS dbo.OpeningBridgeAudit(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, ShopId int NOT NULL, ConfirmationKey uuid NOT NULL,
    DraftRevision bigint NOT NULL, ActorId uuid NOT NULL, Action varchar(20) NOT NULL, Phase varchar(16) NOT NULL,
    Payload jsonb NOT NULL, CreatedAt timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(ShopId,ConfirmationKey,Action,Phase));
