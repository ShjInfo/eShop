CREATE TABLE dbo.PosElectronicReceipt(
    OrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    Token char(64) NOT NULL UNIQUE CHECK(Token ~ '^[0-9a-f]{64}$'),
    ExpiresOnUtc timestamptz NOT NULL,
    RevokedOnUtc timestamptz
);
CREATE TABLE dbo.PosInvoiceRequest(
    OrderId bigint PRIMARY KEY REFERENCES dbo.PosElectronicReceipt(OrderId),
    RequestKey uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    Title varchar(150) NOT NULL,
    TaxNumber varchar(32),
    Email varchar(254),
    Phone varchar(32),
    Amount numeric(18,4) NOT NULL CHECK(Amount>0),
    Status varchar(12) NOT NULL DEFAULT 'Pending' CHECK(Status IN ('Pending','Issued','Rejected')),
    CreatedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CHECK(Email IS NOT NULL OR Phone IS NOT NULL)
);
ALTER TABLE dbo.ShopInstance ADD COLUMN PosReceiptAddress varchar(500);
ALTER TABLE dbo.ShopInstance ADD COLUMN PosReceiptValidityDays smallint NOT NULL DEFAULT 30 CHECK(PosReceiptValidityDays BETWEEN 1 AND 365);
