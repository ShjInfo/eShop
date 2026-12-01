ALTER TABLE dbo.ShopInstance
    ADD COLUMN MemberPlanEnabled boolean NOT NULL DEFAULT false,
    ADD COLUMN MemberPlanName varchar(120) NOT NULL DEFAULT '',
    ADD COLUMN MemberConsumptionTerms varchar(8000) NOT NULL DEFAULT '',
    ADD COLUMN MemberPlanVersion bigint NOT NULL DEFAULT 0;
