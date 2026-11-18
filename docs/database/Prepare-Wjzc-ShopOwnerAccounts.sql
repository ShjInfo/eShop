SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
IF DB_NAME() <> N'wjzc' THROW 51332,'This migration is restricted to the wjzc platform database.',1;
IF COL_LENGTH(N'dbo.Shop',N'OwnerSubject') IS NULL
    ALTER TABLE dbo.Shop ADD OwnerSubject nvarchar(200) NULL;
GO
UPDATE s SET OwnerSubject=a.ApplicantSubject
FROM dbo.Shop s CROSS APPLY(SELECT TOP(1) ApplicantSubject FROM dbo.ShopApplication WHERE ShopId=s.Id ORDER BY CreatedOnUtc DESC) a
WHERE s.OwnerSubject IS NULL;
