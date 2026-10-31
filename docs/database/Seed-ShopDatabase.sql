:on error exit

USE [$(ShopDatabaseName)];
GO

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @GlobalShopId int = TRY_CONVERT(int, N'$(GlobalShopId)');
IF @GlobalShopId IS NULL OR @GlobalShopId <= 0
    THROW 51400, 'GlobalShopId must be a positive integer.', 1;
IF NOT EXISTS (SELECT 1 FROM dbo.ShopInstance WHERE Id = 1 AND GlobalShopId = @GlobalShopId)
    THROW 51401, 'The target database does not belong to the requested shop.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    INSERT dbo.Customer(GlobalPersonId, CustomerNumber, Status, JoinedOnUtc, LastSynchronizedOnUtc)
    SELECT p.PersonGuid, CONVERT(nvarchar(50), c.Id),
           CASE WHEN c.Active = 1 AND c.Deleted = 0 THEN 1 ELSE 0 END,
           CONVERT(datetime2(3), c.CreatedOnUtc), SYSUTCDATETIME()
    FROM [$(PlatformDatabaseName)].dbo.Customer c
    JOIN [$(PlatformDatabaseName)].dbo.Person p ON p.Id = c.PersonId
    WHERE c.ShopId = @GlobalShopId
      AND NOT EXISTS (SELECT 1 FROM dbo.Customer local WHERE local.GlobalPersonId = p.PersonGuid);

    INSERT dbo.Category(CategoryKey, SourceTemplateKey, SourceTemplateVersion, Name, Description,
                        DisplayOrder, Published, CreatedOnUtc, UpdatedOnUtc)
    SELECT c.CategoryKey, c.SourceTemplateKey, c.SourceTemplateVersion, c.Name, c.Description,
           c.DisplayOrder, c.Published, CONVERT(datetime2(3), c.CreatedOnUtc), CONVERT(datetime2(3), c.UpdatedOnUtc)
    FROM [$(PlatformDatabaseName)].dbo.Category c
    WHERE c.ShopId = @GlobalShopId
      AND NOT EXISTS (SELECT 1 FROM dbo.Category local WHERE local.CategoryKey = c.CategoryKey);

    UPDATE child
       SET ParentCategoryId = parent.Id
    FROM dbo.Category child
    JOIN [$(PlatformDatabaseName)].dbo.Category sourceChild ON sourceChild.CategoryKey = child.CategoryKey
    JOIN [$(PlatformDatabaseName)].dbo.Category sourceParent ON sourceParent.Id = sourceChild.ParentCategoryId
    JOIN dbo.Category parent ON parent.CategoryKey = sourceParent.CategoryKey
    WHERE sourceChild.ShopId = @GlobalShopId;

    INSERT dbo.Product(ProductKey, SourceTemplateKey, SourceTemplateVersion, Sku, Gtin, Name,
                       ShortDescription, FullDescription, Price, OldPrice, Cost, StockQuantity,
                       TrackInventory, Published, Deleted, CreatedOnUtc, UpdatedOnUtc)
    SELECT p.ProductKey, p.SourceTemplateKey, p.SourceTemplateVersion, p.Sku, p.Gtin, p.Name,
           p.ShortDescription, p.FullDescription, p.Price, NULLIF(p.OldPrice, 0), NULLIF(p.ProductCost, 0),
           CONVERT(decimal(18,4), p.StockQuantity), CASE WHEN p.ManageInventoryMethodId = 0 THEN 0 ELSE 1 END,
           p.Published, p.Deleted, CONVERT(datetime2(3), p.CreatedOnUtc), CONVERT(datetime2(3), p.UpdatedOnUtc)
    FROM [$(PlatformDatabaseName)].dbo.Product p
    WHERE p.ShopId = @GlobalShopId
      AND NOT EXISTS (SELECT 1 FROM dbo.Product local WHERE local.ProductKey = p.ProductKey);

    INSERT dbo.ProductCategory(ProductId, CategoryId, DisplayOrder)
    SELECT localProduct.Id, localCategory.Id, mapping.DisplayOrder
    FROM [$(PlatformDatabaseName)].dbo.Product_Category_Mapping mapping
    JOIN [$(PlatformDatabaseName)].dbo.Product sourceProduct ON sourceProduct.Id = mapping.ProductId
    JOIN [$(PlatformDatabaseName)].dbo.Category sourceCategory ON sourceCategory.Id = mapping.CategoryId
    JOIN dbo.Product localProduct ON localProduct.ProductKey = sourceProduct.ProductKey
    JOIN dbo.Category localCategory ON localCategory.CategoryKey = sourceCategory.CategoryKey
    WHERE sourceProduct.ShopId = @GlobalShopId
      AND sourceCategory.ShopId = @GlobalShopId
      AND NOT EXISTS (
          SELECT 1 FROM dbo.ProductCategory existing
          WHERE existing.ProductId = localProduct.Id AND existing.CategoryId = localCategory.Id);

    UPDATE dbo.DatabaseVersion
       SET Description = N'Initial isolated shop schema and platform shop data'
     WHERE Version = 1;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

SELECT
    (SELECT COUNT(*) FROM dbo.Customer) AS CustomerCount,
    (SELECT COUNT(*) FROM dbo.Category) AS CategoryCount,
    (SELECT COUNT(*) FROM dbo.Product) AS ProductCount;
GO
