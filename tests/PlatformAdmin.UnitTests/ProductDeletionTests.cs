using Dapper;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass,DoNotParallelize]
public sealed class ProductDeletionTests
{
    [TestMethod]
    public async Task CustomerGalleryOnlyReadsPublishedProductsAndTheirOwnImages()
    {
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if (string.IsNullOrWhiteSpace(configured)) Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION for isolated PostgreSQL tests.");
        var database = "eshop_gallery_test_" + Guid.NewGuid().ToString("N");
        var storage = Path.Combine(Path.GetTempPath(), database);
        await using var master = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false }.ConnectionString);
        await master.OpenAsync(); await master.ExecuteAsync($"CREATE DATABASE \"{database}\"");
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(configured) { Database = database }.ConnectionString;
            await using var db = new NpgsqlConnection(connection); await db.OpenAsync();
            using var schema = typeof(HostedShopCommerce).Assembly.GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;
            using var reader = new StreamReader(schema); await db.ExecuteAsync(await reader.ReadToEndAsync());
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:shopdb"] = connection }).Build();
            var repository = new ShopCatalogRepository(config, new TestEnvironment(), Options.Create(new ShopStorageOptions { Root = storage }));
            var ids = (await db.QueryAsync<int>("INSERT INTO dbo.Product(Name,Price,Published) VALUES('公开',100,true),('草稿',100,false),('其他商品',100,true) RETURNING Id::int")).ToArray();
            var ct = CancellationToken.None;
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aK2YAAAAASUVORK5CYII=");
            var key = Guid.NewGuid(); var draftKey = Guid.NewGuid();
            await repository.UploadGalleryImageAsync(ids[0], key, new MemoryStream(png), ct);
            await repository.UploadGalleryImageAsync(ids[1], draftKey, new MemoryStream(png), ct);
            Assert.HasCount(1, await repository.GetGalleryAsync(ids[0], ct, includeUnpublished: false));
            Assert.IsNotNull(await repository.GetGalleryImageAsync(ids[0], key, ct, includeUnpublished: false));
            Assert.HasCount(0, await repository.GetGalleryAsync(ids[1], ct, includeUnpublished: false));
            Assert.IsNull(await repository.GetGalleryImageAsync(ids[1], draftKey, ct, includeUnpublished: false));
            Assert.IsNull(await repository.GetGalleryImageAsync(ids[2], key, ct, includeUnpublished: false));
            Assert.HasCount(1, await repository.GetGalleryAsync(ids[1], ct)); // Management still sees drafts.
            await db.ExecuteAsync("UPDATE dbo.Product SET Deleted=true WHERE Id=@id", new { id = ids[0] });
            Assert.HasCount(0, await repository.GetGalleryAsync(ids[0], ct, includeUnpublished: false));
            Assert.IsNull(await repository.GetGalleryImageAsync(ids[0], key, ct, includeUnpublished: false));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools(); await master.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
            Assert.IsTrue(Path.GetFullPath(storage).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(database, Path.GetFileName(storage));
            if (Directory.Exists(storage)) Directory.Delete(storage, recursive: true);
        }
    }

    [TestMethod]
    public async Task DeletionRejectsStockOrdersAndCartsAndPreservesProduct()
    {
        var configured=Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if(string.IsNullOrWhiteSpace(configured))Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION for isolated PostgreSQL tests.");
        var database="eshop_delete_test_"+Guid.NewGuid().ToString("N");
        await using var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configured){Database="postgres",Pooling=false}.ConnectionString);
        await master.OpenAsync();await master.ExecuteAsync($"CREATE DATABASE \"{database}\"");
        try
        {
            var connection=new NpgsqlConnectionStringBuilder(configured){Database=database}.ConnectionString;
            await using var db=new NpgsqlConnection(connection);await db.OpenAsync();
            using var schema=typeof(HostedShopCommerce).Assembly.GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;
            using var reader=new StreamReader(schema);await db.ExecuteAsync(await reader.ReadToEndAsync());
            await db.ExecuteAsync("INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,OwnerUsername,Name,PlatformBaseUrl) VALUES(1,@key,12,1,@owner,'test','测试店','http://localhost')",new{key=Guid.NewGuid(),owner=Guid.NewGuid()});
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"ConnectionStrings:shopdb",connection}}).Build();
            var repository=new ShopCatalogRepository(config,new TestEnvironment(),Options.Create(new ShopStorageOptions{Root=AppContext.BaseDirectory}));
            var ct=CancellationToken.None;
            await db.ExecuteAsync("INSERT INTO dbo.Product(Name,Price,Published) SELECT '筛选-'||n,1,n<=12 FROM generate_series(1,23) n");
            var all=await repository.GetItemsAsync(0,5,"筛选-",true,ct);Assert.AreEqual(23L,all.Count);Assert.HasCount(5,all.Data);
            var active=await repository.GetItemsAsync(2,5,"筛选-",true,ct,true);Assert.AreEqual(12L,active.Count);Assert.HasCount(2,active.Data);Assert.IsTrue(active.Data.All(x=>x.Published));
            var inactive=await repository.GetItemsAsync(1,5,"筛选-",true,ct,false);Assert.AreEqual(11L,inactive.Count);Assert.HasCount(5,inactive.Data);Assert.IsTrue(inactive.Data.All(x=>!x.Published));
            Assert.AreEqual(0L,(await repository.GetItemsAsync(0,5,"无匹配",true,ct,false)).Count);
            Assert.AreEqual(0L,(await repository.GetItemsAsync(0,5,"筛选-",false,ct,false)).Count);
            await db.ExecuteAsync("""
                UPDATE dbo.Product SET CatalogTypeName=CASE WHEN Id<=22 THEN '分类 A' ELSE '其它分类' END,
                    CatalogBrandName=CASE WHEN Id<=21 THEN '品牌 B' ELSE '其它品牌' END,
                    Tags=CASE WHEN Id<=20 THEN ARRAY['标签 X','其它标签'] ELSE ARRAY['标签 XX'] END WHERE Name LIKE '筛选-%';
                """);
            var combined=await repository.GetItemsAsync(1,5,"筛选-",true,ct,false,"分类 A","品牌 B","标签 X");
            Assert.AreEqual(8L,combined.Count);Assert.HasCount(3,combined.Data);
            Assert.IsTrue(combined.Data.All(x=>!x.Published&&x.CatalogTypeName=="分类 A"&&x.CatalogBrandName=="品牌 B"&&x.Tags!.Contains("标签 X")));
            Assert.AreEqual(22L,(await repository.GetItemsAsync(0,5,"筛选-",true,ct,null,"分类 A")).Count);
            Assert.AreEqual(21L,(await repository.GetItemsAsync(0,5,"筛选-",true,ct,null,null,"品牌 B")).Count);
            Assert.AreEqual(20L,(await repository.GetItemsAsync(0,5,"筛选-",true,ct,null,null,null,"标签 X")).Count);
            Assert.AreEqual(0L,(await repository.GetItemsAsync(0,5,"筛选-",true,ct,null,null,null,"标签")).Count);
            Assert.AreEqual(0L,(await repository.GetItemsAsync(0,5,"筛选-",false,ct,false,"分类 A","品牌 B","标签 X")).Count);
            async Task<ShopCatalogItem> Product(int stock=0)
            {
                var created=await repository.CreateItemAsync(new(){Name="删除校验",Price=10,Published=true},ct);
                // Legacy opening quantities are fixture data, not a catalog AvailableStock write.
                await db.ExecuteAsync("UPDATE dbo.Product SET StockQuantity=@stock WHERE Id=@Id",new{stock,created.Id});
                return (await repository.GetItemAsync(created.Id,ct,true))!;
            }
            async Task Block(ShopCatalogItem product,string reason)
            {
                var result=await ShopProductDeletion.ExecuteAsync(()=>repository.DeleteItemAsync(product.Id,ct));
                Assert.AreEqual(409,((IStatusCodeHttpResult)result).StatusCode);
                Assert.AreEqual("urn:eshop:product-deletion-conflict",((ProblemDetails)((IValueHttpResult)result).Value!).Type);
                StringAssert.Contains(((ProblemDetails)((IValueHttpResult)result).Value!).Detail!,reason);
                var saved=await repository.GetItemAsync(product.Id,ct,true);Assert.IsNotNull(saved);Assert.AreEqual(product.Published,saved.Published);
            }
            var stocked=await Product(1);await Block(stocked,"库存");
            Assert.IsTrue(await repository.UnpublishItemAsync(stocked.Id,ct));
            var unpublished=await repository.GetItemAsync(stocked.Id,ct,true);Assert.IsNotNull(unpublished);
            Assert.IsFalse(unpublished.Published);Assert.AreEqual(stocked.AvailableStock,unpublished.AvailableStock);
            Assert.AreEqual(stocked.Price,unpublished.Price);Assert.AreEqual(stocked.Name,unpublished.Name);Assert.AreEqual(stocked.ProductKey,unpublished.ProductKey);
            Assert.IsTrue(await repository.UnpublishItemAsync(stocked.Id,ct));
            stocked.Published=false;await Block(stocked,"库存");
            Assert.IsTrue(await repository.SetPublicationAsync(stocked.Id,true,ct));
            var republished=await repository.GetItemAsync(stocked.Id,ct);Assert.IsNotNull(republished);Assert.IsTrue(republished.Published);
            Assert.AreEqual(stocked.AvailableStock,republished.AvailableStock);Assert.AreEqual(stocked.ProductKey,republished.ProductKey);
            Assert.IsTrue(await repository.SetPublicationAsync(stocked.Id,true,ct));
            stocked.Published=true;
            stocked.AvailableStock=0;await repository.UpdateItemAsync(stocked.Id,stocked,ct);
            await db.ExecuteAsync("UPDATE dbo.Product SET StockQuantity=0 WHERE Id=@Id",new{stocked.Id});
            Assert.IsTrue(await repository.DeleteItemAsync(stocked.Id,ct));Assert.IsNull(await repository.GetItemAsync(stocked.Id,ct,true));
            Assert.IsFalse(await repository.DeleteItemAsync(stocked.Id,ct));
            Assert.IsFalse(await repository.UnpublishItemAsync(stocked.Id,ct));
            Assert.IsFalse(await repository.SetPublicationAsync(stocked.Id,true,ct));
            Assert.IsFalse(await repository.UnpublishItemAsync(int.MaxValue,ct));
            Assert.IsFalse(await repository.DeleteItemAsync(int.MaxValue,ct));

            var variant=await Product();
            var attribute=await db.ExecuteScalarAsync<long>("INSERT INTO dbo.ProductAttribute(Name) VALUES('规格') RETURNING Id");
            await db.ExecuteAsync("INSERT INTO dbo.ProductAttributeValue(ProductId,ProductAttributeId,Value,StockQuantity) VALUES(@Id,@attribute,'大',1)",new{variant.Id,attribute});
            await Block(variant,"库存");

            var cartProduct=await Product(1);var commerce=new HostedShopCommerce(connection);
            var cart=await commerce.ChangeAsync("customer",new(cartProduct.Id,1,0),ct);
            cartProduct.AvailableStock=0;await repository.UpdateItemAsync(cartProduct.Id,cartProduct,ct);
            await db.ExecuteAsync("UPDATE dbo.Product SET StockQuantity=0 WHERE Id=@Id",new{cartProduct.Id});
            await Block(cartProduct,"购物车");
            await commerce.ChangeAsync("customer",new(cartProduct.Id,0,cart.Revision),ct);
            Assert.IsTrue(await repository.DeleteItemAsync(cartProduct.Id,ct));

            var ordered=await Product(1);cart=await commerce.ChangeAsync("buyer",new(ordered.Id,1,0),ct);
            // Seed imported cancelled history: an uninitialized shop can no longer create a new sale.
            ordered.AvailableStock=0;await repository.UpdateItemAsync(ordered.Id,ordered,ct);
            await db.ExecuteAsync("UPDATE dbo.Product SET StockQuantity=0 WHERE Id=@Id",new{ordered.Id});
            await db.ExecuteAsync("""
                WITH history AS (
                    INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey,PlatformShopOrderKey,OrderNumber,CurrencyCode,Subtotal,PayableAmount,OrderStatus)
                    VALUES(gen_random_uuid(),gen_random_uuid(),'HISTORY-'||gen_random_uuid()::text,'CNY',10,10,4) RETURNING Id)
                INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal)
                SELECT Id,@product,@key,'历史商品',10,1,10 FROM history
                """,new{product=ordered.Id,key=ordered.ProductKey});
            await commerce.ChangeAsync("buyer",new(ordered.Id,0,cart.Revision),ct);
            await Block(ordered,"订单");
            ordered.AvailableStock=0;ordered.Published=false;await repository.UpdateItemAsync(ordered.Id,ordered,ct);
            // Historical orders must still block deletion, including key-only references.
            await db.ExecuteAsync("UPDATE dbo.ShopOrderItem SET ProductId=NULL WHERE ProductId=@Id",new{ordered.Id});
            await Block(ordered,"订单");

            await db.ExecuteAsync("CREATE TABLE public.inventory_items(\"ProductKey\" uuid,\"QuantityOnHand\" numeric,\"QuantityReserved\" numeric,\"QuantityAvailable\" numeric)");
            var warehouse=await Product();
            await db.ExecuteAsync("INSERT INTO public.inventory_items VALUES(@ProductKey,0,1,0)",new{warehouse.ProductKey});
            await Block(warehouse,"库存");
            await db.ExecuteAsync("UPDATE public.inventory_items SET \"QuantityReserved\"=0");
            Assert.IsTrue(await repository.DeleteItemAsync(warehouse.Id,ct));

            // A cart write in flight holds the same product lock; deletion must see it after commit.
            var concurrent=await Product(1);
            await using var writer=new NpgsqlConnection(connection);await writer.OpenAsync();await using var tx=await writer.BeginTransactionAsync();
            await writer.ExecuteAsync("SELECT Id FROM dbo.Product WHERE Id=@Id FOR UPDATE",new{concurrent.Id},tx);
            await writer.ExecuteAsync("INSERT INTO dbo.HostedCart(Subject) VALUES('concurrent'); INSERT INTO dbo.HostedCartItem VALUES('concurrent',@Id,@ProductKey,1); UPDATE dbo.Product SET StockQuantity=0 WHERE Id=@Id",new{concurrent.Id,concurrent.ProductKey},tx);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var deletion=repository.DeleteItemAsync(concurrent.Id,timeout.Token);
            await tx.CommitAsync();
            var conflict=await Assert.ThrowsExactlyAsync<ProductDeletionConflictException>(()=>deletion);StringAssert.Contains(conflict.Message,"购物车");
            Assert.IsNotNull(await repository.GetItemAsync(concurrent.Id,ct,true));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();await master.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }
    private sealed class TestEnvironment:IWebHostEnvironment
    {
        public string ApplicationName{get;set;}="Tests";public string EnvironmentName{get;set;}="Test";
        public string ContentRootPath{get;set;}=AppContext.BaseDirectory;public string WebRootPath{get;set;}=AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();public IFileProvider WebRootFileProvider{get;set;}=new NullFileProvider();
    }
}
