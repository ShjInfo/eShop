using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task ShopMessagesResolveOwnerRetainShopScopeAndSupportReplyWithoutDuplicateDelivery()=>WithCommerceAsync(async(service,db,id,config)=>
    {
        var ct=CancellationToken.None;
        var owner=(await Repository.GetManagedShopsAsync(id,ct)).Single().OwnerSubject!;
        var buyer="shop-message-buyer-"+Guid.NewGuid();
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());
        using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","customer");
        client.DefaultRequestHeaders.Add("X-Test-Subject",buyer);
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var request=new SendPlatformMessage(Guid.NewGuid(),"must-not-receive","店铺留言","请问营业时间？",ShopId:id,ExpectedSenderSubject:buyer);
        using var sent=await client.PostAsJsonAsync("/api/messages",request);Assert.AreEqual(HttpStatusCode.OK,sent.StatusCode);
        using var retry=await client.PostAsJsonAsync("/api/messages",request);Assert.AreEqual(HttpStatusCode.OK,retry.StatusCode);
        var inbox=await Repository.GetMessagesAsync(owner,null,ct);
        Assert.AreEqual(1,inbox.Count(x=>x.Id==request.Id));
        Assert.IsFalse((await Repository.GetMessagesAsync("recipient-account",null,ct)).Any(x=>x.Id==request.Id));
        await using var platform=new NpgsqlConnection(ConnectionString);
        Assert.AreEqual(id,await platform.ExecuteScalarAsync<int>("SELECT ShopId FROM dbo.PlatformPrivateMessage WHERE Id=@Id",new{request.Id}));
        using var conflict=await client.PostAsJsonAsync("/api/messages",request with{Text="其他内容"});Assert.AreEqual(HttpStatusCode.Conflict,conflict.StatusCode);
        using var invalid=await client.PostAsJsonAsync("/api/messages",request with{Id=Guid.NewGuid(),ShopId=int.MaxValue});Assert.AreEqual(HttpStatusCode.Conflict,invalid.StatusCode);
        using var mixed=await client.PostAsJsonAsync("/api/messages",request with{Id=Guid.NewGuid(),ApplicationId=Guid.NewGuid()});Assert.AreEqual(HttpStatusCode.BadRequest,mixed.StatusCode);
        using var accountChanged=await client.PostAsJsonAsync("/api/messages",request with{Id=Guid.NewGuid(),ExpectedSenderSubject="previous-customer"});Assert.AreEqual(HttpStatusCode.Conflict,accountChanged.StatusCode);
        await Repository.ReplyMessageAsync(request.Id,new(Guid.NewGuid(),"营业时间已告知"),owner,null,"店主",ct);
        Assert.AreEqual("营业时间已告知",(await Repository.GetMessagesAsync(buyer,null,ct)).Single().Text);
        await platform.ExecuteAsync("UPDATE dbo.Shop SET IsDisabled=true WHERE Id=@id",new{id});
        using var disabled=await client.PostAsJsonAsync("/api/messages",request with{Id=Guid.NewGuid()});Assert.AreEqual(HttpStatusCode.Conflict,disabled.StatusCode);
    });

    private static async Task WithCommerceAsync(Func<HostedShopCommerce,NpgsqlConnection,int,IConfiguration,Task> test)
    {
        var application=await Repository.SubmitApplicationAsync("commerce-"+Guid.NewGuid(),Submit(),CancellationToken.None);
        var approved=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(await OwnerAsync()),"通过"),true,CancellationToken.None);
        var id=approved.ShopId!.Value;
        await using(var platform=new NpgsqlConnection(ConnectionString))await platform.ExecuteAsync("UPDATE dbo.ShopApplication SET Status=2 WHERE Id=@Id",new{application.Id});
        var prefix="eshop_commerce_test_"+Guid.NewGuid().ToString("N")[..8];
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ConnectionStrings:platformdb"]=ConnectionString,["ShopProvisioning:DatabasePrefix"]=prefix,
            ["ShopProvisioning:PlatformBaseUrl"]="https://platform.test",["Identity:Url"]="https://identity.test"}).Build();
        var database=ShopProvisioningService.DatabaseName(config,id);
        try
        {
            await new ShopProvisioningService(config,Repository,NullLogger<ShopProvisioningService>.Instance).InitializeAsync(id,CancellationToken.None);
            Assert.AreEqual((byte)2,(await Repository.GetShopAsync(id,CancellationToken.None))!.DatabaseProvisioningStatus);
            var connection=new NpgsqlConnectionStringBuilder(ConnectionString){Database=database}.ConnectionString;
            await using var db=new NpgsqlConnection(connection);await db.OpenAsync();
            await db.ExecuteAsync("INSERT INTO dbo.Product(Name,Price,StockQuantity,Published) VALUES('本店商品',10,5,true)");
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=1");
            await ShopOpeningStockService.ExecuteAsync(db,new(false),Guid.NewGuid(),CancellationToken.None);
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0");
            await test(new HostedShopCommerce(connection),db,id,config);
        }
        finally
        {
            Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(database,"^eshop_commerce_test_[a-f0-9]{8}_[0-9]{10}$"));
            // This fixture owns the runtime it is about to delete. Do not leave delivery work
            // pointing at that deleted database for a later test's global synchronizer.
            await using(var platform=new NpgsqlConnection(ConnectionString))
                await platform.ExecuteAsync("""
                    DELETE FROM dbo.ShopRuntimeStateOutbox WHERE ShopId=@id AND DatabaseName=@database;
                    UPDATE dbo.Shop SET DatabaseName=NULL,DatabaseProvisioningStatus=0 WHERE Id=@id AND DatabaseName=@database;
                    """,new{id,database});
            await using var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString){Database="postgres",Pooling=false}.ConnectionString);
            await master.ExecuteAsync($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
        }
    }
    [TestMethod]
    public Task HostedCartIsPrivateRepricesAndRejectsStaleOrUnavailableProducts()=>WithCommerceAsync(async(service,db,id,config)=>
    {
        var product=await db.ExecuteScalarAsync<int>("SELECT Id::int FROM dbo.Product WHERE Name='本店商品'");
        var ct=CancellationToken.None;
        var cart=await service.GetCartAsync("buyer-a",ct);
        cart=await service.ChangeAsync("buyer-a",new(product,2,cart.Revision),ct);
        Assert.AreEqual(20m,cart.Total);Assert.AreEqual(0,(await service.GetCartAsync("buyer-b",ct)).Items.Count);
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ChangeAsync("buyer-a",new(product,3,0),ct))).StatusCode);
        await db.ExecuteAsync("UPDATE dbo.Product SET Price=11 WHERE Id=@product",new{product});
        var request=new StoreCheckoutRequest(Guid.NewGuid(),cart.Revision,20,new("收件人","1234567","测试地址"));
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.CheckoutAsync("buyer-a",Guid.NewGuid(),request,ct))).StatusCode);
        Assert.AreEqual(5,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product WHERE Id=@product",new{product}));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM dbo.ShopOrder"));
        Assert.AreEqual(22m,(await service.GetCartAsync("buyer-a",ct)).Total);
        await db.ExecuteAsync("UPDATE dbo.Product SET ProductKey=@key WHERE Id=@product",new{key=Guid.NewGuid(),product});
        Assert.IsFalse((await service.GetCartAsync("buyer-a",ct)).CanCheckout);
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ChangeAsync("buyer-a",new(product,3,cart.Revision),ct))).StatusCode);
        await db.ExecuteAsync("UPDATE dbo.Product SET Published=false WHERE Id=@product",new{product});
        Assert.IsFalse((await service.GetCartAsync("buyer-a",ct)).CanCheckout);
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ChangeAsync("buyer-a",new(product,3,cart.Revision),ct))).StatusCode);
        cart=await service.ChangeAsync("buyer-a",new(product,0,cart.Revision),ct);Assert.IsEmpty(cart.Items);
    });
    [TestMethod]
    public Task HostedCheckoutIsAtomicIdempotentAndCancelRestoresStockOnce()=>WithCommerceAsync(async(service,db,id,config)=>
    {
        var ct=CancellationToken.None;var person=Guid.NewGuid();
        var product=await db.ExecuteScalarAsync<int>("SELECT Id::int FROM dbo.Product WHERE Name='本店商品'");
        var a=await service.ChangeAsync("a",new(product,4,0),ct);var b=await service.ChangeAsync("b",new(product,4,0),ct);
        var request=new StoreCheckoutRequest(Guid.NewGuid(),a.Revision,a.Total,new("客户A","1234567","地址A"));
        var replies=await Task.WhenAll(service.CheckoutAsync("a",person,request,ct),service.CheckoutAsync("a",person,request,ct));
        Assert.AreEqual(replies[0].OrderNumber,replies[1].OrderNumber);Assert.AreEqual(0,replies[0].PaymentStatus);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM dbo.ShopOrder"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product WHERE Id=@product",new{product}));
        Assert.IsEmpty((await service.GetCartAsync("a",ct)).Items);
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.CheckoutAsync("b",Guid.NewGuid(),request,ct))).StatusCode);
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.CheckoutAsync("a",person,request with{ExpectedTotal=1},ct))).StatusCode);
        var failed=new StoreCheckoutRequest(Guid.NewGuid(),b.Revision,b.Total,new("客户B","1234567","地址B"));
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.CheckoutAsync("b",Guid.NewGuid(),failed,ct))).StatusCode);
        Assert.AreEqual(4,(await service.GetCartAsync("b",ct)).Items[0].Quantity);
        Assert.IsEmpty(await service.OrdersAsync("b",ct));
        Assert.AreEqual(404,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.CancelAsync("b",request.RequestId,ct))).StatusCode);
        await service.CancelAsync("a",request.RequestId,ct);await service.CancelAsync("a",request.RequestId,ct);
        Assert.AreEqual(5,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product WHERE Id=@product",new{product}));
        Assert.AreEqual(4,(await service.OrdersAsync("a",ct))[0].OrderStatus);
        var restored=await service.CheckoutAsync("a",person,request,ct);Assert.AreEqual(4,restored.OrderStatus);
    });
    [TestMethod]
    public Task ConcurrentBuyersCannotOversellTheSameShopProduct()=>WithCommerceAsync(async(service,db,id,config)=>
    {
        var ct=CancellationToken.None;var product=await db.ExecuteScalarAsync<int>("SELECT Id::int FROM dbo.Product WHERE Name='本店商品'");
        var a=await service.ChangeAsync("race-a",new(product,4,0),ct);var b=await service.ChangeAsync("race-b",new(product,4,0),ct);
        async Task<bool> TryBuy(string subject,StoreCart cart)
        {
            try{await service.CheckoutAsync(subject,Guid.NewGuid(),new(Guid.NewGuid(),cart.Revision,cart.Total,new("客户","1234567","地址")),ct);return true;}
            catch(ShopRegistrationException ex)when(ex.StatusCode==409){return false;}
        }
        var results=await Task.WhenAll(TryBuy("race-a",a),TryBuy("race-b",b));
        Assert.AreEqual(1,results.Count(x=>x));Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM dbo.ShopOrder"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product WHERE Id=@product",new{product}));
    });
    [TestMethod]
    public Task HostedBundleAndCouponCheckoutUseEligiblePricesAndReserveExactComponents()=>WithCommerceAsync(async(service,db,_,_)=>
    {
        var ct=CancellationToken.None;
        var buyer="bundle-buyer";
        var person=Guid.NewGuid();
        await service.GetCartAsync(buyer,ct);
        var first=await db.ExecuteScalarAsync<int>("SELECT Id::int FROM dbo.Product WHERE Name='本店商品'");
        var second=await db.ExecuteScalarAsync<int>("INSERT INTO dbo.Product(Name,Price,StockQuantity,Published,VariantConfiguration) VALUES('配件',8,6,true,'{\"AllowsCoupons\":false}') RETURNING Id::int");
        await db.ExecuteAsync("SELECT * FROM dbo.inventory_post(@second,(SELECT Id FROM dbo.Warehouse WHERE IsDefault),6,1,'Initial',gen_random_uuid(),NULL,gen_random_uuid()::text,NULL,NULL)",new{second});
        var bundle=await db.ExecuteScalarAsync<long>("INSERT INTO dbo.ShopBundle(Name,TotalPrice) VALUES('组合套餐',12) RETURNING Id");
        await db.ExecuteAsync("INSERT INTO dbo.ShopBundleLine(BundleId,ProductId,Quantity) VALUES(@bundle,@first,1),(@bundle,@second,2)",new{bundle,first,second});
        await db.ExecuteAsync("INSERT INTO dbo.ShopCoupon(Code,Name,IsPercentage,Discount,Enabled) VALUES('SAVE50','减半',true,50,true),('FIXED','固定减',false,99,true)");
        Assert.AreEqual(3,(await service.GetBundlesAsync(ct)).Single().AvailableStock);

        var cart=await service.ChangeAsync(buyer,new(0,2,0){BundleId=bundle},ct);
        Assert.AreEqual(24m,cart.Total);
        Assert.IsFalse(cart.Items.Single().AllowsCoupons);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ChangeCouponAsync(buyer,new("save50",cart.Revision),ct));
        cart=await service.ChangeAsync(buyer,new(first,2,cart.Revision),ct);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ChangeAsync(buyer,new(first,4,cart.Revision),ct));
        cart=await service.ChangeAsync(buyer,new(second,1,cart.Revision),ct);
        var fixedPrice=await service.ChangeCouponAsync(buyer,new("FIXED",cart.Revision),ct);
        Assert.AreEqual(20m,fixedPrice.CouponDiscount);
        cart=await service.ChangeCouponAsync(buyer,new(" save50 ",fixedPrice.Revision),ct);
        Assert.AreEqual(52m,cart.Subtotal);
        Assert.AreEqual(10m,cart.CouponDiscount);
        Assert.AreEqual(42m,cart.Total);

        var request=new StoreCheckoutRequest(Guid.NewGuid(),cart.Revision,cart.Total,new("客户","1234567","地址")){ExpectedQuote=cart.Quote};
        await db.ExecuteAsync("UPDATE dbo.ShopCoupon SET Enabled=false WHERE Code='SAVE50'");
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.CheckoutAsync(buyer,person,request,ct));
        await db.ExecuteAsync("UPDATE dbo.ShopCoupon SET Enabled=true WHERE Code='SAVE50'");
        await db.ExecuteAsync("UPDATE dbo.ShopBundleLine SET Quantity=1 WHERE BundleId=@bundle AND ProductId=@second",new{bundle,second});
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.CheckoutAsync(buyer,person,request,ct));
        await db.ExecuteAsync("UPDATE dbo.ShopBundleLine SET Quantity=2 WHERE BundleId=@bundle AND ProductId=@second",new{bundle,second});

        var order=await service.CheckoutAsync(buyer,person,request,ct);
        Assert.AreEqual(42m,order.Total);
        Assert.AreEqual("SAVE50",order.CouponCode);
        Assert.AreEqual(10m,order.CouponDiscount);
        Assert.AreEqual(2,order.Items.Single(line=>line.ProductId==0).Components.Single(part=>part.ProductId==second).Quantity);
        Assert.AreEqual(order.OrderNumber,(await service.CheckoutAsync(buyer,person,request,ct)).OrderNumber);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product WHERE Id=@first",new{first}));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product WHERE Id=@second",new{second}));
        Assert.IsNull((await service.GetCartAsync(buyer,ct)).CouponCode);

        await db.ExecuteAsync("DELETE FROM dbo.ShopBundle WHERE Id=@bundle",new{bundle});
        await service.CancelAsync(buyer,request.RequestId,ct);
        await service.CancelAsync(buyer,request.RequestId,ct);
        Assert.AreEqual(5,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product WHERE Id=@first",new{first}));
        Assert.AreEqual(6,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product WHERE Id=@second",new{second}));
    });

    [TestMethod]
    public Task HostedProductPricingUsesQuantityAttributesOfferAndCouponInOrder()=>WithCommerceAsync(async(service,db,_,_)=>
    {
        var ct=CancellationToken.None;
        const string buyer="variant-buyer";
        await service.GetCartAsync(buyer,ct);
        var product=await db.ExecuteScalarAsync<int>("SELECT Id::int FROM dbo.Product");
        var red=Guid.NewGuid();var blue=Guid.NewGuid();var large=Guid.NewGuid();
        var now=DateTimeOffset.UtcNow;
        var offer=new eShop.Shop.API.ShopProductOffer(true,20m,now.AddHours(-1),now.AddHours(1));
        var config=new eShop.Shop.API.ShopVariantConfiguration(
            [new(red,"颜色","红色",5),new(blue,"颜色","蓝色",2),new(large,"尺寸","大号",10)],
            [new([red,large],-3)],[new(3,80),new(5,70)],offer);
        Task SetConfig(eShop.Shop.API.ShopVariantConfiguration current)=>db.ExecuteAsync(
            "UPDATE dbo.Product SET Price=100,VariantConfiguration=CAST(@json AS jsonb) WHERE Id=@product",
            new{product,json=System.Text.Json.JsonSerializer.Serialize(current)});
        await db.ExecuteAsync("SELECT * FROM dbo.inventory_post(@product,(SELECT Id FROM dbo.Warehouse WHERE IsDefault),15,1,'Adjustment',gen_random_uuid(),NULL,gen_random_uuid()::text,NULL,NULL)",new{product});
        await SetConfig(config);
        await db.ExecuteAsync("INSERT INTO dbo.ShopCoupon(Code,Name,IsPercentage,Discount,Enabled) VALUES('TEN','减一成',true,10,true)");
        var cart=await service.ChangeAsync(buyer,new(product,2,0){AttributeValueIds=[large,red]},ct);
        Assert.AreEqual(89.6m,cart.Items.Single().UnitPrice);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ChangeAsync(buyer,
            new(product,1,cart.Revision){AttributeValueIds=[red,blue]},ct));
        cart=await service.ChangeAsync(buyer,new(product,3,cart.Revision){AttributeValueIds=[blue]},ct);
        Assert.AreEqual(2,cart.Items.Count);
        Assert.AreEqual(65.6m,cart.Items.Single(line=>line.AttributeValueIds.Contains(red)).UnitPrice);
        Assert.AreEqual(57.6m,cart.Items.Single(line=>line.AttributeValueIds.Contains(blue)).UnitPrice);
        cart=await service.ChangeCouponAsync(buyer,new("TEN",cart.Revision),ct);
        Assert.AreEqual(304m,cart.Subtotal);
        Assert.AreEqual(30.4m,cart.CouponDiscount);
        Assert.AreEqual(273.6m,cart.Total);

        var person=Guid.NewGuid();
        var request=new StoreCheckoutRequest(Guid.NewGuid(),cart.Revision,cart.Total,new("客户","1234567","地址")){ExpectedQuote=cart.Quote};
        await SetConfig(config with { Offer=offer with { StartsAt=now.AddHours(-2),EndsAt=now.AddHours(-1) } });
        Assert.AreEqual(380m,(await service.GetCartAsync(buyer,ct)).Subtotal);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.CheckoutAsync(buyer,person,request,ct));
        await SetConfig(config with { Offer=offer with { IsPercentage=false,Discount=5m } });
        Assert.AreEqual(355m,(await service.GetCartAsync(buyer,ct)).Subtotal);
        await SetConfig(config with { Offer=offer with { Discount=100m } });
        Assert.AreEqual(0m,(await service.GetCartAsync(buyer,ct)).Subtotal);
        await SetConfig(config with { Offer=offer with { StartsAt=now.AddHours(1),EndsAt=now.AddHours(2) } });
        Assert.AreEqual(380m,(await service.GetCartAsync(buyer,ct)).Subtotal);
        await SetConfig(config with { Values=config.Values.Where(option=>option.Id!=red).ToArray(), Combinations=[] });
        Assert.IsFalse((await service.GetCartAsync(buyer,ct)).CanCheckout);
        await SetConfig(config);

        var order=await service.CheckoutAsync(buyer,person,request,ct);
        Assert.AreEqual(273.6m,order.Total);
        Assert.AreEqual("红色",order.Items.SelectMany(line=>line.Attributes).Single(option=>option.Id==red).Value);
        Assert.AreEqual(15,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product"));
        await service.CancelAsync(buyer,request.RequestId,ct);
        Assert.AreEqual(20,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product"));
    });

    [TestMethod]
    public Task HostedAttributeDefinitionsCanBeManagedOnlyByShopOwner()=>WithCommerceAsync(async(service,db,id,config)=>
    {
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());
        using var client=app.GetTestClient();
        var url=$"/api/hosted-shops/{id}/api/attribute-definitions";
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        client.DefaultRequestHeaders.Add("X-Test-User","customer");
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync(url)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-User");
        client.DefaultRequestHeaders.Add("X-Test-User","shop-owner");
        var owner=(await Repository.GetShopOwnershipAsync(id,CancellationToken.None)).OwnerPersonGuid!.Value;
        client.DefaultRequestHeaders.Add("X-Test-Person",owner.ToString());
        var created=await client.PostAsJsonAsync(url,new StoreAttributeInput("颜色",0," 红色；蓝色； "));
        Assert.AreEqual(HttpStatusCode.OK,created.StatusCode);
        var attribute=(await created.Content.ReadFromJsonAsync<StoreAttributeDefinition>())!;
        Assert.AreEqual("红色；蓝色",attribute.Values);
        Assert.AreEqual(HttpStatusCode.Conflict,(await client.PostAsJsonAsync(url,new StoreAttributeInput("颜色",2,""))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PutAsJsonAsync(url+"/"+attribute.Id,new StoreAttributeInput("尺寸",1,"1.0；2"))).StatusCode);
        var edited=(await client.GetFromJsonAsync<StoreAttributeDefinition[]>(url))!.Single();
        Assert.AreEqual("尺寸",edited.Name);
        Assert.AreEqual("1；2",edited.Values);
        var productId=await db.ExecuteScalarAsync<int>("SELECT Id::int FROM dbo.Product");
        var productUrl=$"/api/hosted-shops/{id}/api/catalog/items/{productId}";
        var choiceId=Guid.NewGuid();
        var choice=new eShop.Shop.API.ShopVariantValue(choiceId,"尺寸","3",2m,Kind:1,
            DefinitionId:edited.Id,Required:true,Control:1);
        var update=new eShop.Shop.API.ShopCatalogItem
        {
            Name="本店商品",Price=10,AvailableStock=5,Published=true,
            Variants=new([choice],[])
        };
        var saved=await client.PutAsJsonAsync(productUrl,update);
        Assert.AreEqual(HttpStatusCode.OK,saved.StatusCode,await saved.Content.ReadAsStringAsync());
        var savedItem=(await saved.Content.ReadFromJsonAsync<eShop.Shop.API.ShopCatalogItem>())!;
        Assert.AreEqual(choice,savedItem.Variants!.Values.Single());
        Assert.AreEqual("1；2",(await client.GetFromJsonAsync<StoreAttributeDefinition[]>(url))!.Single().Values);
        Assert.AreEqual(HttpStatusCode.Conflict,(await client.DeleteAsync(url+"/"+attribute.Id)).StatusCode);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ChangeAsync("required-attribute",
            new(productId,1,0),CancellationToken.None));
        var cart=await service.ChangeAsync("required-attribute",new(productId,1,0){AttributeValueIds=[choiceId]},CancellationToken.None);
        Assert.AreEqual(12m,cart.Total);
        update.Variants=new([choice with { DefinitionId=long.MaxValue }],[]);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.PutAsJsonAsync(productUrl,update)).StatusCode);
        update.Variants=new([],[]);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PutAsJsonAsync(productUrl,update)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent,(await client.DeleteAsync(url+"/"+attribute.Id)).StatusCode);
        Assert.IsEmpty((await client.GetFromJsonAsync<StoreAttributeDefinition[]>(url))!);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM dbo.Product"));
    });

    [TestMethod]
    public Task HostedProductReviewsEnforceProductSettingsAndShopOwnership()=>WithCommerceAsync(async(service,db,id,config)=>
    {
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());
        using var client=app.GetTestClient();
        var product=await db.ExecuteScalarAsync<int>("SELECT Id::int FROM dbo.Product");
        var root=$"/api/hosted-shops/{id}";
        var buyerUrl=$"{root}/commerce/products/{product}/reviews";
        var managerUrl=root+"/api/reviews";
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        client.DefaultRequestHeaders.Add("X-Test-User","customer");
        client.DefaultRequestHeaders.Add("X-Test-Person",Guid.NewGuid().ToString());
        Assert.AreEqual(HttpStatusCode.Conflict,(await client.PutAsJsonAsync(buyerUrl,new StoreReviewInput("评论",null))).StatusCode);
        await db.ExecuteAsync("UPDATE dbo.Product SET VariantConfiguration=CAST(@settings AS jsonb)",
            new { settings=System.Text.Json.JsonSerializer.Serialize(new { AllowsComments=true, AllowsRatings=false }) });
        Assert.AreEqual(HttpStatusCode.Conflict,(await client.PutAsJsonAsync(buyerUrl,new StoreReviewInput("评论",5))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PutAsJsonAsync(buyerUrl,new StoreReviewInput("评论",null))).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync(managerUrl)).StatusCode);
        await db.ExecuteAsync("UPDATE dbo.Product SET VariantConfiguration=CAST(@settings AS jsonb)",
            new { settings=System.Text.Json.JsonSerializer.Serialize(new { AllowsComments=true, AllowsRatings=true }) });
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.PutAsJsonAsync(buyerUrl,new StoreReviewInput("评论",6))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PutAsJsonAsync(buyerUrl,new StoreReviewInput("更新后的评论",5))).StatusCode);
        var buyerPage=(await client.GetFromJsonAsync<StoreReviewPage>(buyerUrl))!;
        Assert.IsTrue(buyerPage.AllowsRatings);
        Assert.AreEqual(5,buyerPage.OwnReview!.Rating);
        Assert.AreEqual("更新后的评论",buyerPage.Items.Single().Comment);
        var reviewId=buyerPage.Items.Single().ReviewId;
        Assert.AreNotEqual(Guid.Empty,reviewId);
        var replyUrl=$"{managerUrl}/{reviewId}/reply";
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PutAsJsonAsync(replyUrl,new StoreReviewReplyInput("无权回复"))).StatusCode);
        var buyerPerson=client.DefaultRequestHeaders.GetValues("X-Test-Person").Single();
        client.DefaultRequestHeaders.Remove("X-Test-User");
        client.DefaultRequestHeaders.Add("X-Test-User","shop-owner");
        client.DefaultRequestHeaders.Remove("X-Test-Person");
        var owner=(await Repository.GetShopOwnershipAsync(id,CancellationToken.None)).OwnerPersonGuid!.Value;
        client.DefaultRequestHeaders.Add("X-Test-Person",owner.ToString());
        var managerPage=(await client.GetFromJsonAsync<StoreReviewPage>(managerUrl))!;
        Assert.AreEqual("本店商品",managerPage.Items.Single().ProductName);
        Assert.AreEqual(5,managerPage.Items.Single().Rating);
        Assert.IsNull(managerPage.OwnReview);
        var partialName=Uri.EscapeDataString("店商品");
        Assert.AreEqual(1,(await client.GetFromJsonAsync<StoreReviewPage>($"{managerUrl}?productName={partialName}&rating=5"))!.Items.Length);
        var combinedFilter=$"{managerUrl}?productName={partialName}&rating=5";
        Assert.AreEqual(1,(await client.GetFromJsonAsync<StoreReviewPage>(combinedFilter+"&replied=false"))!.Items.Length);
        Assert.IsEmpty((await client.GetFromJsonAsync<StoreReviewPage>(combinedFilter+"&replied=true"))!.Items);
        Assert.IsEmpty((await client.GetFromJsonAsync<StoreReviewPage>($"{managerUrl}?productName={partialName}&rating=4"))!.Items);
        Assert.IsEmpty((await client.GetFromJsonAsync<StoreReviewPage>($"{managerUrl}?productName=missing&rating=5"))!.Items);
        Assert.IsEmpty((await client.GetFromJsonAsync<StoreReviewPage>($"{managerUrl}?rating=0"))!.Items);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.GetAsync($"{managerUrl}?rating=6")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.PutAsJsonAsync(replyUrl,new StoreReviewReplyInput(" "))).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound,(await client.PutAsJsonAsync($"{managerUrl}/{Guid.NewGuid()}/reply",new StoreReviewReplyInput("回复"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PutAsJsonAsync(replyUrl,new StoreReviewReplyInput("感谢您的评价"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PutAsJsonAsync(replyUrl,new StoreReviewReplyInput("感谢您的反馈"))).StatusCode);
        Assert.AreEqual("感谢您的反馈",(await client.GetFromJsonAsync<StoreReviewPage>(managerUrl))!.Items.Single().Reply);
        Assert.AreEqual(1,(await client.GetFromJsonAsync<StoreReviewPage>(combinedFilter+"&replied=true"))!.Items.Length);
        Assert.IsEmpty((await client.GetFromJsonAsync<StoreReviewPage>(combinedFilter+"&replied=false"))!.Items);
        await db.ExecuteAsync("UPDATE dbo.HostedProductReview SET UpdatedOnUtc=TIMESTAMPTZ '2026-11-09 23:59:59+08'");
        var start=Uri.EscapeDataString("2026-11-09T00:00:00+08:00");
        var end=Uri.EscapeDataString("2026-11-10T00:00:00+08:00");
        var datedFilter=combinedFilter+"&replied=true";
        Assert.AreEqual(1,(await client.GetFromJsonAsync<StoreReviewPage>($"{datedFilter}&from={start}&until={end}"))!.Items.Length);
        Assert.IsEmpty((await client.GetFromJsonAsync<StoreReviewPage>($"{datedFilter}&from={end}"))!.Items);
        Assert.IsEmpty((await client.GetFromJsonAsync<StoreReviewPage>($"{datedFilter}&until={start}"))!.Items);
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.GetAsync($"{datedFilter}&from={end}&until={start}")).StatusCode);
        var earlierReviewer=Guid.NewGuid();
        await db.ExecuteAsync("""
            INSERT INTO dbo.HostedProductReview(ProductId,PersonId,Comment,Rating,Reply,UpdatedOnUtc)
            VALUES(@product,@earlierReviewer,'较早的评价',5,'店铺回复',TIMESTAMPTZ '2026-11-09 08:00:00+08')
            """,new{product,earlierReviewer});
        var orderedFilter=$"{datedFilter}&from={start}&until={end}";
        var counted=(await client.GetFromJsonAsync<StoreReviewPage>(orderedFilter+"&page=99"))!;
        Assert.AreEqual(2L,counted.TotalCount);
        Assert.AreEqual(1L,counted.TotalPages);
        Assert.AreEqual(0,counted.PageIndex);
        var empty=(await client.GetFromJsonAsync<StoreReviewPage>($"{datedFilter}&from={end}"))!;
        Assert.AreEqual(0L,empty.TotalCount);
        Assert.AreEqual(0L,empty.TotalPages);
        var newest=(await client.GetFromJsonAsync<StoreReviewPage>(orderedFilter))!.Items;
        var oldest=(await client.GetFromJsonAsync<StoreReviewPage>(orderedFilter+"&oldestFirst=true"))!.Items;
        CollectionAssert.AreEqual(new[]{"更新后的评论","较早的评价"},newest.Select(item=>item.Comment).ToArray());
        CollectionAssert.AreEqual(new[]{"较早的评价","更新后的评论"},oldest.Select(item=>item.Comment).ToArray());
        await db.ExecuteAsync("""
            INSERT INTO dbo.HostedProductReview(ProductId,PersonId,Comment,Rating,Reply,UpdatedOnUtc)
            SELECT @product,gen_random_uuid(),'分页测试',5,'店铺回复',TIMESTAMPTZ '2026-11-09 09:00:00+08'
            FROM generate_series(1,9)
            """,new{product});
        var small=(await client.GetFromJsonAsync<StoreReviewPage>(orderedFilter+"&oldestFirst=true&pageSize=10"))!;
        Assert.AreEqual(11L,small.TotalCount);
        Assert.AreEqual(2L,small.TotalPages);
        Assert.AreEqual(10,small.Items.Length);
        Assert.AreEqual("较早的评价",small.Items[0].Comment);
        var last=(await client.GetFromJsonAsync<StoreReviewPage>(orderedFilter+"&oldestFirst=true&pageSize=10&page=1"))!;
        Assert.AreEqual("更新后的评论",last.Items.Single().Comment);
        await db.ExecuteAsync("DELETE FROM dbo.HostedProductReview WHERE Comment='分页测试'");
        await db.ExecuteAsync("DELETE FROM dbo.HostedProductReview WHERE PersonId=@earlierReviewer",new{earlierReviewer});
        client.DefaultRequestHeaders.Remove("X-Test-User");
        client.DefaultRequestHeaders.Add("X-Test-User","customer");
        client.DefaultRequestHeaders.Remove("X-Test-Person");
        client.DefaultRequestHeaders.Add("X-Test-Person",buyerPerson);
        Assert.AreEqual(HttpStatusCode.OK,(await client.PutAsJsonAsync(buyerUrl,new StoreReviewInput("买家补充",4))).StatusCode);
        var updated=(await client.GetFromJsonAsync<StoreReviewPage>(buyerUrl))!.Items.Single();
        Assert.AreEqual(reviewId,updated.ReviewId);
        Assert.AreEqual("感谢您的反馈",updated.Reply);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.DeleteAsync(replyUrl)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-User");
        client.DefaultRequestHeaders.Add("X-Test-User","shop-owner");
        client.DefaultRequestHeaders.Remove("X-Test-Person");
        client.DefaultRequestHeaders.Add("X-Test-Person",owner.ToString());
        Assert.AreEqual(HttpStatusCode.OK,(await client.DeleteAsync(replyUrl)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK,(await client.DeleteAsync(replyUrl)).StatusCode);
        Assert.IsNull((await client.GetFromJsonAsync<StoreReviewPage>(managerUrl))!.Items.Single().Reply);
        client.DefaultRequestHeaders.Remove("X-Test-User");
        client.DefaultRequestHeaders.Add("X-Test-User","customer");
        client.DefaultRequestHeaders.Remove("X-Test-Person");
        client.DefaultRequestHeaders.Add("X-Test-Person",buyerPerson);
        var remaining=(await client.GetFromJsonAsync<StoreReviewPage>(buyerUrl))!.Items.Single();
        Assert.IsNull(remaining.Reply);
        Assert.AreEqual("买家补充",remaining.Comment);
        Assert.AreEqual(4,remaining.Rating);
    });

    [TestMethod]
    public Task HostedCommerceEndpointsUseLoggedInBuyerAndRetainHistoryWhenShopDisabled()=>WithCommerceAsync(async(service,db,id,config)=>
    {
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());using var client=app.GetTestClient();
        var root=$"/api/hosted-shops/{id}/commerce";
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync(root+"/cart")).StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-User","customer");client.DefaultRequestHeaders.Add("X-Test-Subject","customer-a");
        client.DefaultRequestHeaders.Add("X-Test-Person",Guid.NewGuid().ToString());client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");
        var directory=(await client.GetFromJsonAsync<List<ShopDirectoryEntry>>($"/api/shops/directory?shopId={id}"))!;
        Assert.AreEqual(Submit().Description,directory.Single().Introduction);
        var product=await db.ExecuteScalarAsync<int>("SELECT Id::int FROM dbo.Product WHERE Name='本店商品'");
        var result=await client.PutAsJsonAsync(root+"/cart",new StoreCartChange(product,2,0));Assert.AreEqual(HttpStatusCode.OK,result.StatusCode);
        var cart=(await result.Content.ReadFromJsonAsync<StoreCart>())!;
        var request=new StoreCheckoutRequest(Guid.NewGuid(),cart.Revision,cart.Total,new("收件人","1234567","测试地址"));
        var submitted=await client.PostAsJsonAsync(root+"/checkout",request);Assert.AreEqual(HttpStatusCode.OK,submitted.StatusCode);
        Assert.AreEqual(0,(await submitted.Content.ReadFromJsonAsync<StoreOrder>())!.PaymentStatus);
        await using var platform=new NpgsqlConnection(ConnectionString);await platform.ExecuteAsync("UPDATE dbo.Shop SET IsDisabled=true WHERE Id=@id",new{id});
        Assert.AreEqual(HttpStatusCode.Locked,(await client.GetAsync(root+"/cart")).StatusCode);
        Assert.AreEqual(1,(await client.GetFromJsonAsync<List<StoreOrder>>(root+"/orders"))!.Count);
        Assert.IsTrue((await client.GetFromJsonAsync<List<ShopDirectoryEntry>>("/api/shops/directory?history=true"))!.Any(s=>s.Id==id));
        client.DefaultRequestHeaders.Remove("X-Test-Subject");client.DefaultRequestHeaders.Add("X-Test-Subject","customer-b");
        Assert.IsEmpty((await client.GetFromJsonAsync<List<StoreOrder>>(root+"/orders"))!);
        Assert.AreEqual(HttpStatusCode.NotFound,(await client.PostAsync(root+$"/orders/{request.RequestId}/cancel",null)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-Subject");client.DefaultRequestHeaders.Add("X-Test-Subject","customer-a");
        Assert.AreEqual(HttpStatusCode.OK,(await client.PostAsync(root+$"/orders/{request.RequestId}/cancel",null)).StatusCode);
        Assert.AreEqual(5,await db.ExecuteScalarAsync<int>("SELECT StockQuantity::int FROM dbo.Product WHERE Id=@product",new{product}));
    });

    [TestMethod]
    public Task LocalListingsCannotEnterHostedCartOrPayment() => WithCommerceAsync(async (_, db, shopId, config) =>
    {
        var publisher = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        await using var platform = new NpgsqlConnection(ConnectionString);
        await platform.OpenAsync();
        await using (var tx = await platform.BeginTransactionAsync())
        {
            await LocalListings.InitializeAsync(platform, tx, CancellationToken.None);
            await platform.ExecuteAsync("""
                INSERT INTO dbo.person(personguid,passwordformatid,istaxexempt,active,deleted,star,issystemaccount,createdonutc,lastactivitydateutc)
                VALUES(@publisher,0,false,true,false,0,false,now(),now())
                """, new { publisher }, tx);
            await tx.CommitAsync();
        }

        var store = new LocalListings(config, TimeProvider.System);
        await using var app = await TestAppAsync(selfHostingSettings: config.AsEnumerable());
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User", "customer");
        client.DefaultRequestHeaders.Add("X-Test-Subject", publisher.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Person", publisher.ToString());
        client.DefaultRequestHeaders.Authorization = new("Bearer", "customer-token");
        var root = $"/api/hosted-shops/{shopId}/commerce";
        var leaves = new[]
        {
            ("housing-offer", "owner", "month", true), ("housing-wanted", "seeker", "month", false),
            ("job-opening", "employer", "hour", true), ("job-wanted", "candidate", "hour", false),
            ("used-goods", "seller", "item", false), ("recycling", "collector", "item", true)
        };
        foreach (var (category, role, unit, requiresGrant) in leaves)
        {
            Guid? grant = requiresGrant ? await store.GrantAsync(reviewer,
                new(publisher, category, "测试主体", "isolated-review", DateTimeOffset.UtcNow.AddDays(10)), CancellationToken.None) : null;
            var listing = await store.PublishAsync(publisher, "isolated-listing-publisher", new(Guid.NewGuid(), category, "371083", "测试同城信息",
                "信息价格不得成为应收", 7, role, grant.HasValue ? "测试主体" : null, "测试片区", "周六", 50, 60, unit, grant), CancellationToken.None);
            using var cart = await client.PutAsJsonAsync(root + "/cart", new { productId = listing.Id, quantity = 1, expectedRevision = 0 });
            Assert.AreEqual(HttpStatusCode.BadRequest, cart.StatusCode);
            using var checkout = await client.PostAsJsonAsync(root + "/checkout",
                new StoreCheckoutRequest(Guid.NewGuid(), 0, 50m, new("隔离测试收件人", "1234567", "测试地址")));
            Assert.AreEqual(HttpStatusCode.Conflict, checkout.StatusCode, await checkout.Content.ReadAsStringAsync());
            using var payment = await client.PostAsync(root + $"/payment/{listing.Id}", null);
            Assert.AreEqual(HttpStatusCode.NotFound, payment.StatusCode, await payment.Content.ReadAsStringAsync());
        }
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
    });
}
