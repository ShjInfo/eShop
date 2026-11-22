-- Original document evidence is append-only and does not modify voucher entries or fund balances.
CREATE TABLE dbo.VoucherDocument (
    DocumentKey uuid PRIMARY KEY,
    VoucherId bigint NOT NULL REFERENCES dbo.Voucher(Id),
    FileName varchar(200) NOT NULL,
    ContentType varchar(50) NOT NULL CHECK (ContentType IN ('image/png','image/jpeg','application/pdf')),
    Data bytea NOT NULL CHECK (octet_length(Data) BETWEEN 1 AND 2097152),
    ContentHash char(64) NOT NULL,
    CreatedBy uuid NOT NULL,
    CreatedOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX IX_VoucherDocument_Voucher ON dbo.VoucherDocument(VoucherId, CreatedOnUtc, DocumentKey);
