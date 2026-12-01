ALTER TABLE dbo.VoucherDocument ADD COLUMN LineNo integer;
ALTER TABLE dbo.VoucherDocument ADD CONSTRAINT FK_VoucherDocument_VoucherEntry
    FOREIGN KEY (VoucherId, LineNo) REFERENCES dbo.VoucherEntry(VoucherId, LineNo);
