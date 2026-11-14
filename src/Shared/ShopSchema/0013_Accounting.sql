CREATE TABLE dbo.AccountingPeriod (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    PeriodKey uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    Year integer NOT NULL CHECK (Year BETWEEN 1 AND 9999),
    Month integer NOT NULL CHECK (Month BETWEEN 1 AND 12),
    Status integer NOT NULL DEFAULT 0 CHECK (Status IN (0,1)),
    ClosedOnUtc timestamptz,
    ClosedBy uuid,
    OpeningRevision bigint NOT NULL DEFAULT 0 CHECK (OpeningRevision >= 0),
    UNIQUE (Year,Month),
    CHECK ((Status=0 AND ClosedOnUtc IS NULL AND ClosedBy IS NULL)
        OR (Status=1 AND ClosedOnUtc IS NOT NULL AND ClosedBy IS NOT NULL))
);

CREATE TABLE dbo.Account (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    AccountCode varchar(20) NOT NULL UNIQUE,
    Name varchar(100) NOT NULL,
    Category integer NOT NULL CHECK (Category BETWEEN 1 AND 5),
    Direction integer NOT NULL CHECK (Direction IN (1,2)),
    ParentId bigint REFERENCES dbo.Account(Id),
    Level integer NOT NULL CHECK (Level > 0),
    IsLeaf boolean NOT NULL DEFAULT true,
    IsActive boolean NOT NULL DEFAULT true,
    Auxiliary varchar(40)
);

CREATE TABLE dbo.AccountMapping (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    MappingKey uuid NOT NULL UNIQUE DEFAULT gen_random_uuid(),
    PeriodId bigint REFERENCES dbo.AccountingPeriod(Id),
    BusinessEvent varchar(50) NOT NULL,
    DebitAccountCode varchar(20) NOT NULL REFERENCES dbo.Account(AccountCode),
    CreditAccountCode varchar(20) NOT NULL REFERENCES dbo.Account(AccountCode),
    TaxAccountCode varchar(20) REFERENCES dbo.Account(AccountCode),
    Auxiliary varchar(100),
    IsActive boolean NOT NULL DEFAULT true,
    Revision bigint NOT NULL DEFAULT 1 CHECK (Revision > 0),
    UNIQUE NULLS NOT DISTINCT (PeriodId,BusinessEvent)
);

CREATE TABLE dbo.OpeningBalance (
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    AccountId bigint NOT NULL REFERENCES dbo.Account(Id),
    PeriodId bigint NOT NULL REFERENCES dbo.AccountingPeriod(Id),
    Debit numeric(18,4) NOT NULL,
    Credit numeric(18,4) NOT NULL,
    AuxiliaryKey varchar(200) NOT NULL DEFAULT '',
    Note varchar(500),
    UNIQUE (PeriodId,AccountId,AuxiliaryKey),
    CHECK ((Debit > 0 AND Credit=0) OR (Credit > 0 AND Debit=0))
);

INSERT INTO dbo.Account(AccountCode,Name,Category,Direction,Level,IsLeaf,Auxiliary) VALUES
    ('1001','库存现金',1,1,1,true,NULL),
    ('1002','银行存款',1,1,1,true,'FundAccount'),
    ('1012','其他货币资金-平台',1,1,1,true,'Platform'),
    ('1122','应收账款',1,1,1,true,'Customer'),
    ('1221','其他应收款',1,1,1,true,'EmployeeOrCounterparty'),
    ('1405','库存商品',1,1,1,true,'Product/Warehouse'),
    ('1408','委托加工物资',1,1,1,true,NULL),
    ('1601','固定资产',1,1,1,true,'Asset'),
    ('1602','累计折旧',1,2,1,true,'Asset'),
    ('2202','应付账款',2,2,1,false,'Supplier'),
    ('2203','预收账款',2,2,1,true,'Customer'),
    ('2211','应付职工薪酬',2,2,1,true,'Employee'),
    ('2221','应交税费',2,2,1,false,'Tax'),
    ('3101','实收资本',3,2,1,true,NULL),
    ('3103','本年利润',3,2,1,true,NULL),
    ('3104','利润分配',3,2,1,true,NULL),
    ('6001','主营业务收入',4,2,1,true,'Product/Customer'),
    ('6051','其他业务收入',4,2,1,true,NULL),
    ('6401','主营业务成本',5,1,1,true,'Product/Warehouse'),
    ('6601','销售费用',5,1,1,true,'Department'),
    ('6602','管理费用',5,1,1,true,'Department'),
    ('6603','财务费用',5,1,1,true,'PlatformOrBank'),
    ('6711','营业外支出',5,1,1,true,NULL),
    ('6901','所得税费用',5,1,1,true,NULL);

INSERT INTO dbo.Account(AccountCode,Name,Category,Direction,ParentId,Level,Auxiliary)
SELECT child.Code,child.Name,parent.Category,parent.Direction,parent.Id,2,parent.Auxiliary
FROM (VALUES ('2202','220201','应付账款-暂估'), ('2202','220202','应付账款-供应商'),
    ('2221','222101','应交税费-销项'), ('2221','222102','应交税费-进项')) child(ParentCode,Code,Name)
JOIN dbo.Account parent ON parent.AccountCode=child.ParentCode;

-- Baselines for configurable legs. Other voucher legs and conditional rules belong to 0014.
INSERT INTO dbo.AccountMapping(BusinessEvent,DebitAccountCode,CreditAccountCode,TaxAccountCode,Auxiliary) VALUES
    ('GoodsReceipt','1405','220201',NULL,'Supplier/Warehouse'),
    ('PurchaseReturn','220201','1405',NULL,'Supplier/Warehouse'),
    ('SalesDelivery','1122','6001','222101','Customer/Product'),
    ('SalesDeliveryCost','6401','1405',NULL,'Product/Warehouse'),
    ('SalesReturn','6001','1122','222101','Customer/Product'),
    ('SalesReturnCost','1405','6401',NULL,'Product/Warehouse'),
    ('Refund','6001','1012','222101','Customer/Order'),
    ('Settlement','1012','1122',NULL,'Platform'),
    ('ManualReceipt','1001','1122',NULL,'Customer'),
    ('ManualPayment','220202','1001',NULL,'Supplier'),
    ('PurchasePayment','220202','1002',NULL,'Supplier'),
    ('Stocktake','1405','1405',NULL,'Product/Warehouse'),
    ('StockTransfer','1405','1405',NULL,'Product/Warehouse');
