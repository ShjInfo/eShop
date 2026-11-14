CREATE TABLE dbo.ShopPaymentQr(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    QrKey uuid NOT NULL UNIQUE,
    Name varchar(80) NOT NULL,
    Provider varchar(20) NOT NULL CHECK (Provider IN ('WeChat','Alipay','Bank','Other')),
    MerchantName varchar(120) NOT NULL,
    AccountMask varchar(40) NOT NULL,
    FundAccountId bigint NOT NULL REFERENCES dbo.FundAccount(Id),
    Image bytea NOT NULL CHECK (octet_length(Image) BETWEEN 1 AND 262144),
    Mime varchar(30) NOT NULL CHECK (Mime IN ('image/png','image/jpeg')),
    IsDefault boolean NOT NULL DEFAULT false,
    IsActive boolean NOT NULL DEFAULT true,
    RowVersion bigint NOT NULL DEFAULT 1,
    CreatedBy uuid NOT NULL,
    CreatedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UpdatedBy uuid,
    UpdatedOnUtc timestamptz,
    CHECK (NOT IsDefault OR IsActive)
);
CREATE UNIQUE INDEX UX_ShopPaymentQr_Default ON dbo.ShopPaymentQr((1)) WHERE IsDefault;
ALTER TABLE dbo.PosPaymentTender ADD COLUMN Reference varchar(80),
    ADD COLUMN ConfirmedBy uuid, ADD COLUMN ConfirmedOnUtc timestamptz;
CREATE INDEX IX_PosPaymentTender_Reference ON dbo.PosPaymentTender(Reference) WHERE Reference IS NOT NULL;
ALTER TABLE dbo.PosRefund ADD COLUMN Reference varchar(80);
ALTER TABLE dbo.PosShift ADD COLUMN ExpectedQr numeric(18,4) NOT NULL DEFAULT 0,
    ADD COLUMN CountedQr numeric(18,4), ADD COLUMN QrDifference numeric(18,4);
CREATE TABLE dbo.PosShiftQrCheck(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    ShiftId bigint NOT NULL REFERENCES dbo.PosShift(Id),
    CountedQr numeric(18,4) NOT NULL CHECK (CountedQr>=0),
    Difference numeric(18,4) NOT NULL,
    Note varchar(500),
    Actor uuid NOT NULL,
    CreatedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX IX_PosShiftQrCheck_Shift ON dbo.PosShiftQrCheck(ShiftId,Id DESC);
