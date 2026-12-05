INSERT INTO dbo.Account(AccountCode,Name,Category,Direction,Level,IsLeaf,Auxiliary) VALUES
    ('2241','其他应付款',2,2,1,true,'Counterparty'),
    ('6301','营业外收入',4,2,1,true,NULL)
ON CONFLICT (AccountCode) DO NOTHING;

INSERT INTO dbo.AccountMapping(BusinessEvent,DebitAccountCode,CreditAccountCode,Auxiliary) VALUES
    ('RentalRentReceipt','1012','2203','Rental/Order'),
    ('RentalDepositReceipt','1012','2241','Rental/Order'),
    ('RentalEarned','2203','6051','Rental/Order'),
    ('RentalLateFee','2241','6051','Rental/Order'),
    ('RentalRepairCompensation','2241','6301','Rental/Order'),
    ('RentalDepositRefund','2241','1012','Rental/Order')
ON CONFLICT (PeriodId,BusinessEvent) DO NOTHING;
