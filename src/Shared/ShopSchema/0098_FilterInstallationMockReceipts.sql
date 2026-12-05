ALTER TABLE dbo.FundTransaction DROP CONSTRAINT FundTransaction_SourceType_check,
    ADD CONSTRAINT FundTransaction_SourceType_check CHECK (SourceType IN
    ('ManualReceipt','ManualPayment','PurchasePayment','Refund','Settlement','Opening','Adjustment','PosSale','PosRefund','RepairReceipt','CleaningReceipt','FilterInstallationReceipt'));
