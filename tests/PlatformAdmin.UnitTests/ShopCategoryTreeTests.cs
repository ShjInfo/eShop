using Dapper;
using eShop.Shop.API;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
namespace PlatformAdmin.UnitTests;

[TestClass,DoNotParallelize]
public sealed class ShopCategoryTreeTests
{
    [TestMethod]
    public async Task CategoryTreePersistsMovesRejectsCyclesAndPreservesProducts()
    {
        var configured=Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");if(string.IsNullOrWhiteSpace(configured))Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION.");
        var database="eshop_category_tree_"+Guid.NewGuid().ToString("N");
        await using var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configured){Database="postgres",Pooling=false}.ConnectionString);await master.OpenAsync();
        await master.ExecuteAsync($"CREATE DATABASE \"{database}\"");
        try
        {
            var connection=new NpgsqlConnectionStringBuilder(configured){Database=database}.ConnectionString;await using var db=new NpgsqlConnection(connection);
            using var schema=typeof(HostedShopCommerce).Assembly.GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;using var reader=new StreamReader(schema);await db.ExecuteAsync(await reader.ReadToEndAsync());
            await db.ExecuteAsync("INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,OwnerUsername,Name,PlatformBaseUrl) VALUES(1,@key,12,1,@owner,'test','测试店','http://localhost')",new{key=Guid.NewGuid(),owner=Guid.NewGuid()});
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"ConnectionStrings:shopdb",connection}}).Build();
            var repo=new ShopCatalogRepository(config,new Host(),Options.Create(new ShopStorageOptions{Root=AppContext.BaseDirectory}));var ct=CancellationToken.None;
            var root=await repo.SaveMetadataAsync("categories",null,"服饰",ct,0);
            var child=await repo.SaveMetadataAsync("categories",null,"女装",ct,root.Id);
            var leaf=await repo.SaveMetadataAsync("categories",null,"连衣裙",ct,child.Id);
            var second=await repo.SaveMetadataAsync("categories",null,"家居",ct,0);
            var tree=await repo.GetMetadataAsync("categories",null,0,100,ct);Assert.AreEqual(4L,tree.Count);
            var saved=tree.Data.Single(x=>x.Id==leaf.Id);Assert.AreEqual(child.Id,saved.ParentId);Assert.AreEqual("服饰 / 女装 / 连衣裙",saved.Path);Assert.AreEqual(2,saved.Depth);
            Assert.AreEqual(3L,(await repo.GetMetadataAsync("categories","服饰",0,100,ct)).Count);
            await Assert.ThrowsExactlyAsync<ArgumentException>(()=>repo.SaveMetadataAsync("categories",root.Id,root.Name,ct,leaf.Id));
            await Assert.ThrowsExactlyAsync<ArgumentException>(()=>repo.SaveMetadataAsync("categories",child.Id,child.Name,ct,child.Id));
            await Assert.ThrowsExactlyAsync<ArgumentException>(()=>repo.SaveMetadataAsync("categories",null,"无效父级",ct,long.MaxValue));
            var brand=await repo.SaveMetadataAsync("brands",null,"品牌",ct);
            await Assert.ThrowsExactlyAsync<ArgumentException>(()=>repo.SaveMetadataAsync("categories",null,"错误父级",ct,brand.Id));
            var product=await repo.CreateItemAsync(new(){Name="测试分类商品",CatalogTypeName=leaf.Name},ct);
            await repo.SaveMetadataAsync("categories",root.Id,"服装",ct); // Old clients preserve parent links when omitted.
            Assert.AreEqual("服装 / 女装 / 连衣裙",(await repo.GetMetadataAsync("categories",null,0,100,ct)).Data.Single(x=>x.Id==leaf.Id).Path);
            await repo.SaveMetadataAsync("categories",child.Id,child.Name,ct,second.Id);
            Assert.AreEqual("家居 / 女装 / 连衣裙",(await repo.GetMetadataAsync("categories",null,0,100,ct)).Data.Single(x=>x.Id==leaf.Id).Path);
            await Assert.ThrowsExactlyAsync<ArgumentException>(()=>repo.DeleteMetadataAsync("categories",child.Id,ct));
            Assert.IsNotNull(await repo.GetItemAsync(product.Id,ct,true));
            await repo.SaveMetadataAsync("categories",leaf.Id,"夏季连衣裙",ct);
            Assert.AreEqual("夏季连衣裙",(await repo.GetItemAsync(product.Id,ct,true))!.CatalogTypeName);
            await repo.SaveMetadataAsync("categories",leaf.Id,"夏季连衣裙",ct,0);
            Assert.IsNull((await repo.GetMetadataAsync("categories",null,0,100,ct)).Data.Single(x=>x.Id==leaf.Id).ParentId);
            Assert.IsTrue(await repo.DeleteMetadataAsync("categories",child.Id,ct));Assert.IsTrue(await repo.DeleteMetadataAsync("categories",leaf.Id,ct));
            Assert.IsTrue(string.IsNullOrEmpty((await repo.GetItemAsync(product.Id,ct,true))!.CatalogTypeName));
            await Assert.ThrowsExactlyAsync<ArgumentException>(()=>repo.SaveMetadataAsync("categories",null,"家居",ct,0));
            Assert.AreEqual(2L,(await repo.GetMetadataAsync("categories",null,0,100,ct)).Count);
            var nodes=new[]{new ShopCategoryCopyNode(10001,null,"家居"),new(10002,10001,"家居"),new(10003,10002,"装饰"),new(10004,10001,"照明")};
            var copied=await repo.CopyCategoryTreeAsync(new(10001,second.Id,"家居",nodes),ct);Assert.AreEqual(4,copied.Count);Assert.AreEqual(2,copied.RenamedCount);
            tree=await repo.GetMetadataAsync("categories",null,0,100,ct);Assert.AreEqual(6L,tree.Count);
            var copiedRoot=tree.Data.Single(x=>x.Id==copied.RootId);Assert.AreEqual(second.Id,copiedRoot.ParentId);Assert.AreEqual("家居（副本）",copiedRoot.Name);
            var copiedChild=tree.Data.Single(x=>x.ParentId==copied.RootId&&x.Name.StartsWith("家居"));
            var copiedLeaf=tree.Data.Single(x=>x.ParentId==copiedChild.Id);Assert.AreEqual("装饰",copiedLeaf.Name);Assert.AreEqual(3,copiedLeaf.Depth);
            Assert.AreNotEqual((long)nodes[0].SourceId,copiedRoot.Id);Assert.AreEqual(2,tree.Data.Count(x=>x.ParentId==copiedRoot.Id));
            await repo.SaveMetadataAsync("categories",copiedChild.Id,"本店子分类",ct);Assert.AreEqual("家居",nodes[1].Name);
            Assert.IsTrue(await repo.DeleteMetadataAsync("categories",copiedLeaf.Id,ct));Assert.AreEqual("装饰",nodes[2].Name);
            var before=(await repo.GetMetadataAsync("categories",null,0,100,ct)).Count;
            await Assert.ThrowsExactlyAsync<ArgumentException>(()=>repo.CopyCategoryTreeAsync(new(10001,0,"无效",[new(10001,null,"根"),new(10002,999,"缺失父级")]),ct));
            await Assert.ThrowsExactlyAsync<ArgumentException>(()=>repo.CopyCategoryTreeAsync(new(10001,0,"无效",[new(10001,null,"根"),new(10002,10003,"循环甲"),new(10003,10002,"循环乙")]),ct));
            await Assert.ThrowsExactlyAsync<ArgumentException>(()=>repo.CopyCategoryTreeAsync(new(10001,long.MaxValue,"无效",nodes),ct));
            Assert.AreEqual(before,(await repo.GetMetadataAsync("categories",null,0,100,ct)).Count);
            await db.ExecuteAsync("""
                CREATE FUNCTION dbo.reject_category_copy() RETURNS trigger LANGUAGE plpgsql AS $copy$
                BEGIN IF NEW.Name='失败节点' THEN RAISE EXCEPTION 'copy rejected'; END IF; RETURN NEW; END $copy$;
                CREATE TRIGGER reject_category_copy BEFORE INSERT ON dbo.CatalogMetadata FOR EACH ROW EXECUTE FUNCTION dbo.reject_category_copy();
                """);
            await Assert.ThrowsExactlyAsync<PostgresException>(()=>repo.CopyCategoryTreeAsync(new(10001,0,"不应部分保存",[new(10001,null,"根"),new(10002,10001,"失败节点")]),ct));
            Assert.AreEqual(before,(await repo.GetMetadataAsync("categories",null,0,100,ct)).Count);
            Assert.IsFalse((await repo.GetMetadataAsync("categories",null,0,100,ct)).Data.Any(x=>x.Name=="不应部分保存"));
            await db.ExecuteAsync("DROP TRIGGER reject_category_copy ON dbo.CatalogMetadata; DROP FUNCTION dbo.reject_category_copy()");

        }
        finally
        {
            NpgsqlConnection.ClearAllPools();await master.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }
    [TestMethod]
    public async Task ProductVariantAndQuantityPricesRoundTripAndRejectInvalidUpdates()
    {
        var configured=Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");if(string.IsNullOrWhiteSpace(configured))Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION.");
        var database="eshop_product_pricing_"+Guid.NewGuid().ToString("N");
        await using var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configured){Database="postgres",Pooling=false}.ConnectionString);await master.OpenAsync();
        await master.ExecuteAsync($"CREATE DATABASE \"{database}\"");
        try
        {
            var connection=new NpgsqlConnectionStringBuilder(configured){Database=database}.ConnectionString;await using var db=new NpgsqlConnection(connection);
            using var schema=typeof(HostedShopCommerce).Assembly.GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;using var reader=new StreamReader(schema);await db.ExecuteAsync(await reader.ReadToEndAsync());
            await db.ExecuteAsync("INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,OwnerUsername,Name,PlatformBaseUrl) VALUES(1,@key,12,1,@owner,'test','测试店','http://localhost')",new{key=Guid.NewGuid(),owner=Guid.NewGuid()});
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"ConnectionStrings:shopdb",connection}}).Build();
            var repo=new ShopCatalogRepository(config,new Host(),Options.Create(new ShopStorageOptions{Root=AppContext.BaseDirectory}));var ct=CancellationToken.None;
            var color = new ShopVariantValue(Guid.NewGuid(), "颜色", "蓝色", 5m);
            var size = new ShopVariantValue(Guid.NewGuid(), "尺寸", "42", 10m, Kind: 1);
            var combination = new ShopVariantCombination([color.Id, size.Id], -2m);
            var startsAt = new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.FromHours(8));
            var offer = new ShopProductOffer(true, 20m, startsAt, startsAt.AddHours(1));
            var product = await repo.CreateItemAsync(new()
            {
                Name = "阶梯价商品",
                Price = 100m,
                Variants = new([color, size], [combination], [new(20, 70m), new(10, 80m)], offer, AllowsCoupons: false, AllowsComments: true, AllowsRatings: true,
                    TrialMode: "TryBeforeBuying", TrialTerms: "到店试用1天", HasPurchaseLottery: true, LotteryTerms: "每单1次，月底开奖")
            }, ct);

            var loaded = (await repo.GetItemAsync(product.Id, ct, true))!;
            Assert.AreEqual(100m, loaded.Price);
            CollectionAssert.AreEqual(new[] { color, size }, loaded.Variants!.Values);
            CollectionAssert.AreEqual(combination.ValueIds, loaded.Variants.Combinations.Single().ValueIds);
            Assert.AreEqual(-2m, loaded.Variants.Combinations.Single().PriceAdjustment);
            CollectionAssert.AreEqual(new[] { new ShopQuantityPrice(10, 80m), new(20, 70m) }, loaded.Variants.QuantityPrices);
            Assert.AreEqual(offer, loaded.Variants.Offer);
            Assert.AreEqual(false, loaded.Variants.AllowsCoupons);
            Assert.AreEqual(TimeSpan.Zero, loaded.Variants.Offer!.StartsAt.Offset);
            Assert.AreEqual("TryBeforeBuying", loaded.Variants.TrialMode);
            Assert.AreEqual("到店试用1天", loaded.Variants.TrialTerms);
            Assert.AreEqual(true, loaded.Variants.HasPurchaseLottery);
            Assert.AreEqual("每单1次，月底开奖", loaded.Variants.LotteryTerms);

            var oldClient = new ShopCatalogItem { Name = product.Name, Price = 95m };
            await repo.UpdateItemAsync(product.Id, oldClient, ct);
            Assert.AreEqual(2, (await repo.GetItemAsync(product.Id, ct, true))!.Variants!.QuantityPrices!.Length);

            var invalid = new ShopCatalogItem
            {
                Name = product.Name,
                Price = 50m,
                Variants = new([color], [new([color.Id], -6m)], [new(10, 0m)])
            };
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => repo.UpdateItemAsync(product.Id, invalid, ct));
            invalid.Variants = new([], [], [new(10, 40m), new(10, 30m)]);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => repo.UpdateItemAsync(product.Id, invalid, ct));
            invalid.Variants = new([], [], [], offer with { Discount = 101m });
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => repo.UpdateItemAsync(product.Id, invalid, ct));
            invalid.Variants = new([], [], [], offer with { EndsAt = startsAt });
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => repo.UpdateItemAsync(product.Id, invalid, ct));
            Assert.AreEqual(offer, (await repo.GetItemAsync(product.Id, ct, true))!.Variants!.Offer);
            Assert.AreEqual(95m, (await repo.GetItemAsync(product.Id, ct, true))!.Price);

            oldClient.Variants = new([], [], []);
            await repo.UpdateItemAsync(product.Id, oldClient, ct);
            Assert.AreEqual(0, (await repo.GetItemAsync(product.Id, ct, true))!.Variants!.QuantityPrices!.Length);
            Assert.IsNull((await repo.GetItemAsync(product.Id, ct, true))!.Variants!.Offer);
            Assert.AreEqual(false, (await repo.GetItemAsync(product.Id, ct, true))!.Variants!.AllowsCoupons);
            var preserved = (await repo.GetItemAsync(product.Id, ct, true))!.Variants!;
            Assert.AreEqual("TryBeforeBuying", preserved.TrialMode);
            Assert.AreEqual(true, preserved.HasPurchaseLottery);
            Assert.AreEqual("到店试用1天", preserved.TrialTerms);
            Assert.AreEqual("每单1次，月底开奖", preserved.LotteryTerms);

            oldClient.Variants = new([], [], [], AllowsCoupons: true);
            var updated = await repo.UpdateItemAsync(product.Id, oldClient, ct);
            Assert.AreEqual(true, updated!.Variants!.AllowsCoupons);
            Assert.AreEqual(true, updated.Variants.AllowsComments);
            Assert.AreEqual(true, updated.Variants.AllowsRatings);
            oldClient.Variants = updated.Variants with { AllowsComments = false, AllowsRatings = false };
            updated = await repo.UpdateItemAsync(product.Id, oldClient, ct);
            Assert.AreEqual(false, updated!.Variants!.AllowsComments);
            Assert.AreEqual(false, updated.Variants.AllowsRatings);

            var coupon = (await repo.SaveCouponAsync(null, new(0, " summer-20 ", "夏季优惠", true, 20m, true), ct))!;
            Assert.AreEqual("SUMMER-20", coupon.Code);
            CollectionAssert.AreEqual(new[] { coupon }, await repo.GetCouponsAsync(ct));
            var duplicate = await Assert.ThrowsExactlyAsync<PostgresException>(() => repo.SaveCouponAsync(null, coupon with { Code = "summer-20" }, ct));
            Assert.AreEqual(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => repo.SaveCouponAsync(coupon.Id, coupon with { Discount = 101m }, ct));
            var disabled = await repo.SaveCouponAsync(coupon.Id, coupon with { Enabled = false, IsPercentage = false, Discount = 5m }, ct);
            Assert.AreEqual(coupon with { Enabled = false, IsPercentage = false, Discount = 5m }, disabled);
            Assert.IsTrue(await repo.DeleteCouponAsync(coupon.Id, ct));
            Assert.IsEmpty(await repo.GetCouponsAsync(ct));

            var accessory = await repo.CreateItemAsync(new() { Name = "配件", Price = 20m }, ct);
            var bundle = (await repo.SaveBundleAsync(null, new(0, "组合套餐", 105m,
                [new(product.Id, 1), new(accessory.Id, 2)]), ct))!;
            var loadedBundle = (await repo.GetBundlesAsync(ct)).Single();
            Assert.AreEqual(105m, loadedBundle.TotalPrice);
            Assert.AreEqual(2, loadedBundle.Lines.Single(line => line.ProductId == accessory.Id).Quantity);
            Assert.AreEqual("配件", loadedBundle.Lines.Single(line => line.ProductId == accessory.Id).ProductName);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => repo.SaveBundleAsync(bundle.Id,
                bundle with { Lines = [new(product.Id, 1), new(int.MaxValue, 2)] }, ct));
            Assert.AreEqual(105m, (await repo.GetBundlesAsync(ct)).Single().TotalPrice);
            await Assert.ThrowsExactlyAsync<ProductDeletionConflictException>(() => repo.DeleteItemAsync(accessory.Id, ct));
            var repriced = await repo.SaveBundleAsync(bundle.Id, bundle with { TotalPrice = 99m }, ct);
            Assert.AreEqual(99m, repriced!.TotalPrice);
            Assert.IsTrue(await repo.DeleteBundleAsync(bundle.Id, ct));
            Assert.IsEmpty(await repo.GetBundlesAsync(ct));
            Assert.IsTrue(await repo.DeleteItemAsync(accessory.Id, ct));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();await master.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");
        }
    }

    private sealed class Host:IWebHostEnvironment
    {
        public string ApplicationName{get;set;}="Tests";public string EnvironmentName{get;set;}="Test";public string ContentRootPath{get;set;}=AppContext.BaseDirectory;public string WebRootPath{get;set;}=AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();public IFileProvider WebRootFileProvider{get;set;}=new NullFileProvider();
    }
}
