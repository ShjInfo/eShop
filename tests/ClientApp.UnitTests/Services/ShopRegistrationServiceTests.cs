using System.Net;
using System.Text;
using System.Text.Json;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels;
using eShop.Shop.API;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class ShopRegistrationServiceTests
{
    [TestMethod]
    public async Task MapDiscoveryReadsPublicBackendWithoutRefreshingCustomerIdentity()
    {
        using var handler=new ResponseHandler(request=>{
            Assert.AreEqual("/platform-admin-api/api/shops/12/local-discovery",request.RequestUri!.AbsolutePath);
            Assert.IsNull(request.Headers.Authorization);
            return Task.FromResult(Json(HttpStatusCode.OK,"""{"items":[{"id":1,"dailyDeal":true,"lottery":false,"newOrSpecial":true}],"currencyCode":"CNY"}"""));
        });
        using var client=new HttpClient(handler);var identity=new RefreshingIdentity();
        var data=await Create(client,identity).GetMapDiscoveryAsync(12,CancellationToken.None);
        Assert.IsTrue(data.Items.Single().DailyDeal);Assert.IsTrue(data.Items.Single().NewOrSpecial);Assert.AreEqual(0,identity.Refreshes);
    }
    [TestMethod]
    public void VoucherDraftFreshnessUsesSupportedTypedFingerprintAndDetectsChangedEntries()
    {
        var original=new ShopVoucherDetail(new(1,Guid.NewGuid(),"VC2026110001","2026-11-12",1,"ManualReceipt",Guid.NewGuid(),1,
            100000,100000,false,null,DateTime.UtcNow,Guid.NewGuid(),null),
            [new(1,1,"1122",0,100000,"CNY",null,null,null,null,null,null,"应收账款")]);
        var displayed=original with {Finding=new("待核查","依据","说明","建议")};
        Assert.AreEqual(ShopRegistrationService.OperationFingerprint(original),
            ShopRegistrationService.OperationFingerprint(displayed with {Finding=null,FundSource=null,Documents=null}));
        var changed=original with {Lines=[original.Lines[0] with {Credit=50000}]};
        Assert.AreNotEqual(ShopRegistrationService.OperationFingerprint(original),ShopRegistrationService.OperationFingerprint(changed));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CartPicturesKeepTheirShopAndRemainPresentAfterQuantityChanges(bool update)
    {
        using var handler=new ResponseHandler(request=>
        {
            Assert.AreEqual("/platform-admin-api/api/hosted-shops/12/commerce/cart",request.RequestUri!.AbsolutePath);
            Assert.AreEqual(update?HttpMethod.Put:HttpMethod.Get,request.Method);
            return Task.FromResult(Json(HttpStatusCode.OK,"""
                {"revision":2,"currencyCode":"CNY","items":[
                {"productId":7,"productKey":"11111111-1111-1111-1111-111111111111","name":"单品","unitPrice":10,"quantity":2,"availableStock":100,"published":true,"deleted":false,"keyMatches":true},
                {"productId":0,"productKey":"00000000-0000-0000-0000-000000000000","name":"组合","unitPrice":20,"quantity":1,"availableStock":100,"published":true,"deleted":false,"keyMatches":true,"bundleId":4,"components":[{"productId":9,"name":"成员","quantity":1}]}]}
                """));
        });
        using var client=new HttpClient(handler);var identity=new IdentityMockService();await identity.SignInAsync();
        var service=Create(client,identity);
        var cart=update?await service.ChangeStoreCartAsync(12,new(7,2,1),TestContext.CancellationToken)
            :await service.GetStoreCartAsync(12,TestContext.CancellationToken);
        Assert.AreEqual("https://gateway.example/platform-admin-api/api/hosted-shops/12/api/catalog/items/7/pic",cart.Items[0].PictureUrl);
        Assert.AreEqual("https://gateway.example/platform-admin-api/api/hosted-shops/12/api/catalog/items/9/pic",cart.Items[1].PictureUrl);
        Assert.AreEqual(2,cart.Items[0].Quantity);
    }
    [TestMethod]
    public async Task OrderPicturesAlwaysUseTheOrderShopAndBundleMemberRatherThanPlatformProductIds()
    {
        using var handler=new ResponseHandler(request=>
        {
            Assert.AreEqual("/platform-admin-api/api/hosted-shops/12/commerce/orders",request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(HttpStatusCode.OK,"""
                [{"requestId":"11111111-1111-1111-1111-111111111111","orderNumber":"ORDER12","total":30,"currencyCode":"CNY","orderStatus":1,"paymentStatus":0,"createdOnUtc":"2026-11-20T00:00:00Z","shippingAddressJson":"{}","items":[
                {"productId":7,"productName":"单品","unitPrice":10,"quantity":1,"total":10},
                {"productId":0,"productName":"组合","unitPrice":20,"quantity":1,"total":20,"components":[{"productId":9,"name":"成员","quantity":1}]}]}]
                """));
        });
        using var client=new HttpClient(handler); var identity=new IdentityMockService(); await identity.SignInAsync();
        var order=(await Create(client,identity).GetStoreOrdersAsync(12,TestContext.CancellationToken)).Single();
        Assert.AreEqual("https://gateway.example/platform-admin-api/api/hosted-shops/12/api/catalog/items/7/pic",order.Items[0].PictureUrl);
        Assert.AreEqual("https://gateway.example/platform-admin-api/api/hosted-shops/12/api/catalog/items/9/pic",order.Items[1].PictureUrl);
    }
    [TestMethod]
    public async Task ShopOperationRoutesKeepTheIdempotencyHeaderOnSessionRenewal()
    {
        var ct = TestContext.CancellationToken;
        var calls = 0;
        using var handler = new ResponseHandler(request =>
        {
            calls++;
            Assert.AreEqual("/api/shop/orders/42/complete", request.RequestUri!.AbsolutePath);
            Assert.AreEqual("complete-key", request.Headers.GetValues("Idempotency-Key").Single());
            Assert.AreEqual(calls == 1 ? "old-session" : "new-session", request.Headers.Authorization?.Parameter);
            return Task.FromResult(calls == 1 ? Json(HttpStatusCode.Unauthorized, "{}") :
                Json(HttpStatusCode.OK, """{"shopOrderId":42,"orderStatus":6,"completedOnUtc":"2026-11-10T00:00:00Z"}"""));
        });
        using var client = new HttpClient(handler);
        var result = await Create(client, new RefreshingIdentity()).PostOperationAsync<object, ShopSalesCompletionResult>(
            new(12, "直连店", true), "/orders/42/complete", null!, "complete-key", ct);
        Assert.AreEqual(42L, result.ShopOrderId);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task StockDraftReusesKeyAfterTimeoutAndRefreshesAfterConflict()
    {
        var ct = TestContext.CancellationToken;
        var keys = new List<string>();
        var balanceCalls = 0;
        using var handler = new ResponseHandler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/directory", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """[{"id":12,"name":"一店","canManage":true}]""");
            StringAssert.StartsWith(path, "/platform-admin-api/api/hosted-shops/12/api/shop/");
            if (path.EndsWith("/capabilities", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """{"inventoryEnabled":true,"role":"Owner","writeMode":0}""");
            if (path.EndsWith("/warehouses", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """[{"id":1,"name":"主仓","isActive":true,"isDefault":true}]""");
            if (path.EndsWith("/balances", StringComparison.Ordinal))
            {
                balanceCalls++;
                return Json(HttpStatusCode.OK, """{"count":0,"data":[]}""");
            }
            StringAssert.EndsWith(path, "/inventory/adjustments");
            var key = request.Headers.GetValues("Idempotency-Key").Single();
            keys.Add(key);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.AreEqual(key, body.RootElement.GetProperty("idempotencyKey").GetString());
            var line = body.RootElement.GetProperty("lines")[0];
            Assert.AreEqual(1.5000m, line.GetProperty("quantity").GetDecimal());
            Assert.AreEqual(0.1250m, line.GetProperty("unitCost").GetDecimal());
            if (keys.Count == 1) throw new TaskCanceledException("simulated timeout");
            return Json(HttpStatusCode.Conflict, """{"detail":"请核对最新库存"}""");
        });
        using var client = new HttpClient(handler);
        var vm = new ShopOperationsViewModel(Create(client, new RefreshingIdentity()), null!, new AcceptOperationsDialog(), null!);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 12, ["productId"] = 28 });
        await vm.InitializeAsync();
        vm.Warehouse = vm.Warehouses.Single();
        vm.AdjustQuantity = 1.5000m.ToString(System.Globalization.CultureInfo.CurrentCulture);
        vm.UnitCost = 0.1250m.ToString(System.Globalization.CultureInfo.CurrentCulture);
        await vm.AdjustCommand.ExecuteAsync(null);
        Assert.Contains("超时", vm.Message);
        await vm.AdjustCommand.ExecuteAsync(null);
        Assert.AreEqual("请核对最新库存", vm.Message);
        Assert.AreEqual(keys[0], keys[1]);
        Assert.AreEqual(2, balanceCalls);
        vm.Remark = "修改备注";
        await vm.AdjustCommand.ExecuteAsync(null);
        Assert.AreNotEqual(keys[1], keys[2]);
    }

    [TestMethod]
    [DataRow(true, "Viewer", 0, false, false)]
    [DataRow(true, "Owner", 2, true, false)]
    [DataRow(false, "Owner", 0, false, false)]
    public async Task CapabilitiesControlReadAndWriteBehavior(bool enabled, string role, int mode, bool show, bool write)
    {
        var requests = 0;
        using var handler = new ResponseHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/directory", StringComparison.Ordinal))
                return Task.FromResult(Json(HttpStatusCode.OK, """[{"id":12,"name":"一店"}]"""));
            if (path.EndsWith("/capabilities", StringComparison.Ordinal))
                return Task.FromResult(Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { inventoryEnabled = enabled, role, writeMode = mode })));
            requests++;
            Assert.AreEqual(HttpMethod.Get, request.Method);
            return Task.FromResult(path.EndsWith("/warehouses", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, "[]") : Json(HttpStatusCode.OK, """{"count":0,"data":[]}"""));
        });
        using var client = new HttpClient(handler);
        var vm = new ShopOperationsViewModel(Create(client, new RefreshingIdentity()), null!, new AcceptOperationsDialog(), null!);
        await vm.InitializeAsync();
        Assert.AreEqual(show, vm.ShowWrites);
        Assert.AreEqual(write, vm.CanWrite);
        await vm.AdjustCommand.ExecuteAsync(null);
        Assert.AreEqual(enabled ? 2 : 0, requests);
    }

    private sealed class AcceptOperationsDialog : IDialogService
    {
        public string? Prompt { get; private set; }
        public Task ShowAlertAsync(string message, string title, string buttonLabel) => Task.CompletedTask;
        public Task<bool> ShowConfirmationAsync(string message, string title, string accept, string cancel)
        {
            Prompt = message;
            return Task.FromResult(true);
        }
    }

    [TestMethod]
    public async Task SwitchingShopDiscardsLateResultsAndResetsDrafts()
    {
        var ct = TestContext.CancellationToken;
        var oldStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ResponseHandler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/directory", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """[{"id":12,"name":"一店"},{"id":13,"name":"二店"}]""");
            if (path.EndsWith("/capabilities", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """{"inventoryEnabled":true,"role":"Owner","writeMode":0}""");
            if (path.EndsWith("/warehouses", StringComparison.Ordinal)) return Json(HttpStatusCode.OK, "[]");
            var old = path.Contains("/12/", StringComparison.Ordinal);
            if (old)
            {
                oldStarted.TrySetResult();
                await releaseOld.Task.WaitAsync(ct);
            }
            return Json(HttpStatusCode.OK, $$"""{"count":1,"data":[{"productId":12,"name":"{{(old ? "旧店商品" : "新店商品")}}"}]}""");
        });
        using var client = new HttpClient(handler);
        var vm = new ShopOperationsViewModel(Create(client, new RefreshingIdentity()), null!, new AcceptOperationsDialog(), null!);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 12, ["productId"] = 28 });
        var opening = vm.InitializeAsync();
        await oldStarted.Task.WaitAsync(ct);
        vm.AdjustQuantity = "2";
        vm.SelectedShop = vm.Shops.Single(shop => shop.Id == 13);
        releaseOld.TrySetResult();
        await opening.WaitAsync(ct);
        Assert.AreEqual(13, vm.SelectedShop.Id);
        Assert.AreEqual("", vm.ProductNumber);
        Assert.AreEqual("", vm.AdjustQuantity);
        Assert.AreEqual("新店商品", ((ShopInventoryBalanceDto)vm.Rows.Single().Value).Name);
    }

    [TestMethod]
    public async Task ReusingOperationsPageForAnotherSectionClearsRowsAndLoadsNewEndpoint()
    {
        var ct = TestContext.CancellationToken;
        var returnsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReturns = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ResponseHandler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/directory", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """[{"id":12,"name":"G9"}]""");
            if (path.EndsWith("/capabilities", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """{"inventoryEnabled":true,"role":"Owner","writeMode":0}""");
            if (path.EndsWith("/warehouses", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "[]");
            if (path.EndsWith("/orders", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """{"count":1,"data":[{"id":42,"orderNumber":"ORDER-42"}]}""");
            if (path.EndsWith("/returns", StringComparison.Ordinal))
            {
                returnsStarted.TrySetResult();
                await releaseReturns.Task.WaitAsync(ct);
                return Json(HttpStatusCode.OK, """{"count":1,"data":[{"id":43,"returnNumber":"RETURN-43","refundStatus":1}]}""");
            }
            throw new InvalidOperationException(path);
        });
        using var client = new HttpClient(handler);
        var vm = new ShopOperationsViewModel(Create(client, new RefreshingIdentity()), null!, new AcceptOperationsDialog(), null!);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["section"] = "shop-orders", ["shopId"] = 12 });
        await vm.InitializeAsync();
        Assert.IsInstanceOfType<ShopSalesOrder>(vm.Rows.Single().Value);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Rows) && vm.Rows.SingleOrDefault()?.Value is ShopSalesReturn)
                loaded.TrySetResult();
        };
        var query = new Dictionary<string, object> { ["section"] = "shop-returns", ["shopId"] = 12 };
        vm.ApplyQueryAttributes(query);
        await returnsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        vm.ApplyQueryAttributes(query);
        Assert.IsEmpty(vm.Rows);
        Assert.IsFalse(vm.IsOrders);
        releaseReturns.TrySetResult();
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Contains("RETURN-43", vm.Rows.Single().Text);
    }

    [TestMethod]
    public async Task SalesPageValidatesWholeUnitsAndReturnsAgainstOriginalDeliveryLine()
    {
        var ct = TestContext.CancellationToken;
        var posts = new List<string>();
        var delivered = false;
        using var handler = new ResponseHandler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/directory", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """[{"id":12,"name":"一店"}]""");
            if (path.EndsWith("/capabilities", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """{"inventoryEnabled":true,"role":"Owner","writeMode":0}""");
            if (path.EndsWith("/warehouses", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """[{"id":1,"name":"主仓","isActive":true,"isDefault":true}]""");
            var order = new { id = 42, orderNumber = "SO-42", payableAmount = 30m, currencyCode = "CNY",
                orderStatus = 1, paymentStatus = 0, deliveryStatus = delivered ? 1 : 0 };
            if (path.EndsWith("/orders", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { count = 1, data = new[] { order } }));
            if (request.Method == HttpMethod.Get && path.EndsWith("/returns", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """{"count":1,"data":[{"returnNumber":"R-1","shopOrderId":42,"quantity":1,"refundStatus":1}]}""");
            if (path.EndsWith("/42", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new
                {
                    order,
                    items = new[] { new { id = 77, productName = "套餐", isBundle = true, quantity = 3,
                        availableToDeliver = delivered ? 1 : 3, deliveredQuantity = delivered ? 2 : 0 } },
                    deliveries = delivered
                        ? new[] { new { id = 88, shopOrderItemId = 77, deliveryNumber = "D-1", quantity = 2, availableToReturn = 2 } } : []
                }));
            posts.Add(path);
            Assert.HasCount(1, request.Headers.GetValues("Idempotency-Key"));
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var line = body.RootElement.GetProperty("lines")[0];
            if (path.EndsWith("/deliveries", StringComparison.Ordinal))
            {
                Assert.AreEqual(77L, line.GetProperty("orderItemId").GetInt64());
                Assert.AreEqual(2m, line.GetProperty("quantity").GetDecimal());
                delivered = true;
                return Json(HttpStatusCode.OK, """{"deliveryNumber":"D-1","items":[]}""");
            }
            StringAssert.EndsWith(path, "/orders/42/returns");
            Assert.AreEqual(88L, line.GetProperty("deliveryItemId").GetInt64());
            Assert.AreEqual(1m, line.GetProperty("quantity").GetDecimal());
            return Json(HttpStatusCode.OK, """{"returnNumber":"R-1","refundStatus":1}""");
        });
        using var client = new HttpClient(handler);
        var dialog = new AcceptOperationsDialog();
        var vm = new ShopOperationsViewModel(Create(client, new RefreshingIdentity()), null!, dialog, null!);
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["section"] = "shop-orders" });
        await vm.InitializeAsync();
        vm.SelectedRow = vm.Rows.Single();
        await vm.OpenSelectedCommand.ExecuteAsync(null);
        vm.SaleLine = vm.SaleLines.Single();
        vm.DeliveryQuantity = "1.5";
        await vm.DeliverCommand.ExecuteAsync(null);
        Assert.IsEmpty(posts);
        vm.DeliveryQuantity = "2";
        await vm.DeliverCommand.ExecuteAsync(null);
        Assert.IsNotNull(dialog.Prompt);
        Assert.Contains("尚未付款", dialog.Prompt);
        Assert.AreEqual(1m, vm.Detail.Items.Single().AvailableToDeliver);
        vm.DeliveryLine = vm.DeliveryLines.Single();
        vm.ReturnQuantity = "1";
        vm.ReturnReason = "退回一套";
        await vm.ReturnCommand.ExecuteAsync(null);
        Assert.Contains("R-1", vm.Message);
        Assert.HasCount(2, posts);

        var returns = new ShopOperationsViewModel(Create(client, new RefreshingIdentity()), null!, dialog, null!);
        returns.ApplyQueryAttributes(new Dictionary<string, object> { ["section"] = "shop-returns" });
        await returns.InitializeAsync();
        Assert.Contains("待退款", returns.Rows.Single().Text);
    }

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task CategorySubtreeCopyUsesSingleRequestAndPreservesSourceParentIds()
    {
        var calls=0;using var handler=new ResponseHandler(async request=>
        {
            calls++;Assert.AreEqual(HttpMethod.Post,request.Method);StringAssert.EndsWith(request.RequestUri!.AbsolutePath,"/api/hosted-shops/12/api/catalog/metadata/categories/copy-tree");
            var copy=JsonSerializer.Deserialize<ShopCategoryCopyRequest>(await request.Content!.ReadAsStringAsync(),new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.AreEqual(100,copy.RootSourceId);Assert.AreEqual(51L,copy.ParentId);Assert.AreEqual("店铺副本",copy.RootName);Assert.HasCount(3,copy.Nodes);Assert.AreEqual(101,copy.Nodes.Single(x=>x.SourceId==102).ParentSourceId);
            return Json(HttpStatusCode.OK,"{\"rootId\":90,\"count\":3,\"renamedCount\":1}");
        });
        using var client=new HttpClient(handler);var service=Create(client,new RefreshingIdentity());
        var result=await service.CopyShopCategoryTreeAsync(12,new(100,51,"店铺副本",[new(100,null,"根"),new(101,100,"子"),new(102,101,"叶")]),CancellationToken.None);
        Assert.AreEqual(1,calls);Assert.AreEqual(90L,result.RootId);Assert.AreEqual(3,result.Count);Assert.AreEqual(1,result.RenamedCount);
    }

    [TestMethod]
    public async Task CategoryParentIsSentAndTreePathDeserializes()
    {
        var edits=new List<ShopMetadataEdit>();using var handler=new ResponseHandler(async request=>
        {
            edits.Add(JsonSerializer.Deserialize<ShopMetadataEdit>(await request.Content!.ReadAsStringAsync(),new JsonSerializerOptions(JsonSerializerDefaults.Web))!);
            return Json(HttpStatusCode.OK,"{\"name\":\"女装\",\"productCount\":2,\"id\":52,\"parentId\":51,\"path\":\"服饰 / 女装\",\"depth\":1}");
        });
        using var client=new HttpClient(handler);var service=Create(client,new RefreshingIdentity());
        var child=await service.SaveShopMetadataAsync(12,"categories",null,"女装",51,CancellationToken.None);Assert.AreEqual(51L,edits[0].ParentId);Assert.AreEqual(51L,child.ParentId);Assert.AreEqual("服饰 / 女装",child.DisplayPath);Assert.AreEqual(1,child.Depth);
        await service.SaveShopMetadataAsync(12,"categories",52,"女装",0,CancellationToken.None);Assert.AreEqual(0L,edits[1].ParentId);
    }

    [TestMethod]
    public async Task SupplierTransportPreservesProductLinksQualificationsAndPrivateFileHeaders()
    {
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);var calls=0;byte[] bytes="%PDF-1.7\nqualification"u8.ToArray();
        var supplier=new eShop.Suppliers.ShopSupplier(5,"供货商","联系人","13800000000","执照","税务","许可","检验","评价",1,DateTime.UtcNow,[new(3,"商品三")],[]);
        using var handler=new ResponseHandler(async request=>
        {
            calls++;Assert.IsNotNull(request.Headers.Authorization);StringAssert.Contains(request.RequestUri!.AbsolutePath,"/api/hosted-shops/12/api/catalog/suppliers");
            if(request.RequestUri.AbsolutePath.EndsWith("/options"))return Json(HttpStatusCode.OK,"[{\"id\":5,\"name\":\"供货商\"}]");
            if(request.Method==HttpMethod.Delete){Assert.AreEqual("?revision=2",request.RequestUri.Query);Assert.IsNull(request.Content);return new HttpResponseMessage(HttpStatusCode.NoContent);}
            if(request.RequestUri.AbsolutePath.EndsWith("/documents/business-license"))
            {
                if(request.Method==HttpMethod.Put)
                {
                    Assert.AreEqual("1",request.Headers.GetValues("X-Supplier-Revision").Single());Assert.AreEqual("营业执照.pdf",Uri.UnescapeDataString(request.Headers.GetValues("X-File-Name").Single()));CollectionAssert.AreEqual(bytes,await request.Content!.ReadAsByteArrayAsync());
                    return Json(HttpStatusCode.OK,JsonSerializer.Serialize(new eShop.Suppliers.SupplierDocumentUpdate(2,new("business-license","营业执照.pdf","application/pdf",bytes.Length,DateTime.UtcNow)),options));
                }
                var file=new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};file.Content.Headers.ContentType=new("application/pdf");return file;
            }
            if(request.Method==HttpMethod.Post||request.Method==HttpMethod.Put)
            {var save=JsonSerializer.Deserialize<eShop.Suppliers.SaveSupplier>(await request.Content!.ReadAsStringAsync(),options)!;Assert.AreEqual("执照",save.BusinessLicense);CollectionAssert.AreEqual(new[]{3},save.ProductIds);return Json(HttpStatusCode.OK,JsonSerializer.Serialize(supplier,options));}
            return request.RequestUri.AbsolutePath.EndsWith("/5")?Json(HttpStatusCode.OK,JsonSerializer.Serialize(supplier,options)):Json(HttpStatusCode.OK,JsonSerializer.Serialize(new eShop.Suppliers.SupplierPage(0,20,1,[supplier]),options));
        });
        using var client=new HttpClient(handler);var service=Create(client,new RefreshingIdentity());
        Assert.AreEqual(5L,(await service.GetSupplierOptionsAsync(12,CancellationToken.None)).Single().Id);
        Assert.AreEqual("商品三",(await service.GetSuppliersAsync(12,"商家",0,CancellationToken.None)).Data.Single().Products.Single().Name);
        var save=new eShop.Suppliers.SaveSupplier("供货商","联系人","13800000000","执照","税务","许可","检验","评价",[3],1);
        await service.SaveSupplierAsync(12,null,save,CancellationToken.None);await service.SaveSupplierAsync(12,5,save,CancellationToken.None);Assert.AreEqual("执照",(await service.GetSupplierAsync(12,5,CancellationToken.None)).BusinessLicense);
        Assert.AreEqual(2L,(await service.UploadSupplierDocumentAsync(12,5,"business-license",1,"营业执照.pdf",bytes,CancellationToken.None)).Revision);
        var content=await service.GetSupplierDocumentAsync(12,5,"business-license",CancellationToken.None);Assert.AreEqual("application/pdf",content.ContentType);CollectionAssert.AreEqual(bytes,content.Data);
        await service.DeleteSupplierAsync(12,5,2,CancellationToken.None);Assert.AreEqual(8,calls);
    }
    [TestMethod]
    public async Task CurrencySettingsUsePublicReadAndAuthenticatedConfigurationEndpoints()
    {
        var config=new eShop.CurrencyDisplay.CurrencyDisplayConfiguration(3,"CNY","USD",[new("CNY","人民币","¥",1,2,true),new("USD","美元","$",0.2m,2,true)]);
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);var requests=new List<string>();
        using var handler=new ResponseHandler(async request=>
        {
            var path=request.RequestUri!.AbsolutePath;requests.Add(request.Method+" "+path);
            if(path.EndsWith("/api/currency-display")){Assert.IsNull(request.Headers.Authorization);return Json(HttpStatusCode.OK,JsonSerializer.Serialize(config,options));}
            Assert.IsNotNull(request.Headers.Authorization);
            if(path.EndsWith("/api/platform/currency-display/latest-rates"))
            {
                Assert.AreEqual(HttpMethod.Post,request.Method);var fetch=JsonSerializer.Deserialize<eShop.CurrencyDisplay.FetchCurrencyRates>(await request.Content!.ReadAsStringAsync(),options)!;
                CollectionAssert.AreEqual(new[]{"USD","HKD"},fetch.CurrencyCodes);
                return Json(HttpStatusCode.OK,JsonSerializer.Serialize(new eShop.CurrencyDisplay.LatestCurrencyRates("ECB","CNY",new(2026,11,6),DateTimeOffset.UtcNow,[new("CNY",1),new("USD",0.15m),new("HKD",1.125m)],[]),options));
            }
            if(path.EndsWith("/api/platform/currency-display"))
            {
                Assert.AreEqual(HttpMethod.Put,request.Method);var save=JsonSerializer.Deserialize<eShop.CurrencyDisplay.SaveCurrencyDisplay>(await request.Content!.ReadAsStringAsync(),options)!;
                Assert.AreEqual(3L,save.Revision);Assert.AreEqual("USD",save.PlatformCurrency);Assert.HasCount(2,save.Currencies);
                return Json(HttpStatusCode.OK,JsonSerializer.Serialize(config,options));
            }
            Assert.EndsWith("/api/shops/12/currency-display",path);
            if(request.Method==HttpMethod.Put)
            {var selected=JsonSerializer.Deserialize<eShop.CurrencyDisplay.SelectShopCurrency>(await request.Content!.ReadAsStringAsync(),options)!;Assert.AreEqual("USD",selected.CurrencyCode);}
            return Json(HttpStatusCode.OK,JsonSerializer.Serialize(new eShop.CurrencyDisplay.ShopCurrencyDisplay(12,"USD",config,request.Method!=HttpMethod.Put),options));
        });
        using var client=new HttpClient(handler);var service=Create(client,new RefreshingIdentity());
        Assert.AreEqual("USD",(await service.GetCurrencyDisplayAsync(CancellationToken.None)).PlatformCurrency);
        await service.SaveCurrencyDisplayAsync(new(3,"USD",config.Currencies),CancellationToken.None);
        Assert.IsTrue((await service.GetShopCurrencyDisplayAsync(12,CancellationToken.None)).UsesPlatformDefault);
        Assert.IsFalse((await service.SetShopCurrencyDisplayAsync(12,"USD",CancellationToken.None)).UsesPlatformDefault);
        Assert.IsTrue((await service.ResetShopCurrencyDisplayAsync(12,CancellationToken.None)).UsesPlatformDefault);
        var latest=await service.FetchLatestCurrencyRatesAsync(["USD","HKD"],CancellationToken.None);Assert.AreEqual(new DateOnly(2026,11,6),latest.RateDate);Assert.AreEqual(0.15m,latest.Rates.Single(x=>x.Code=="USD").Rate);Assert.HasCount(6,requests);
    }
    [TestMethod]
    public async Task MetadataFiltersAreEncodedAndOmittedWhenAllSelected()
    {
        var queries=new List<string>();using var handler=new ResponseHandler(request=>
        {queries.Add(request.RequestUri!.Query);return Task.FromResult(Json(HttpStatusCode.OK,"""{"pageIndex":0,"pageSize":20,"count":0,"data":[]}"""));});
        using var client=new HttpClient(handler);var service=Create(client,new RefreshingIdentity());
        await service.GetStoreProductsAsync(12,true,1,"商品",CancellationToken.None,false,"分类 & A","品牌+B","标签/#",null,7);
        StringAssert.Contains(queries[0],"category="+Uri.EscapeDataString("分类 & A"));StringAssert.Contains(queries[0],"brand="+Uri.EscapeDataString("品牌+B"));StringAssert.Contains(queries[0],"tag="+Uri.EscapeDataString("标签/#"));StringAssert.Contains(queries[0],"published=false");StringAssert.Contains(queries[0],"supplierId=7");
        await service.GetStoreProductsAsync(12,true,0,"",CancellationToken.None,null,null,null,null);
        Assert.IsFalse(queries[1].Contains("&category="));Assert.IsFalse(queries[1].Contains("&brand="));Assert.IsFalse(queries[1].Contains("&tag="));Assert.IsFalse(queries[1].Contains("&supplierId="));
    }
    [TestMethod]
    public async Task ProductStatusFilterUsesOptionalServerQuery()
    {
        var queries=new List<string>();using var handler=new ResponseHandler(request=>
        {queries.Add(request.RequestUri!.Query);return Task.FromResult(Json(HttpStatusCode.OK,"""{"pageIndex":0,"pageSize":20,"count":0,"data":[]}"""));});
        using var client=new HttpClient(handler);var service=Create(client,new RefreshingIdentity());
        foreach(var published in new bool?[]{null,true,false})await service.GetStoreProductsAsync(12,true,2,"测试 商品",CancellationToken.None,published);
        Assert.IsFalse(queries[0].Contains("&published="));StringAssert.Contains(queries[1],"&published=true");StringAssert.Contains(queries[2],"&published=false");
        Assert.IsTrue(queries.All(x=>x.Contains("pageIndex=2")&&x.Contains("includeUnpublished=true")&&x.Contains("name=")));
    }
    [TestMethod]
    public async Task DeletionConflictIsTypedAndUnpublishUsesDedicatedEndpoint()
    {
        var typed=true;var requests=new List<string>();
        using var handler=new ResponseHandler(request=>
        {
            requests.Add(request.Method+" "+request.RequestUri!.AbsolutePath);
            if(request.Method==HttpMethod.Delete)return Task.FromResult(Json(HttpStatusCode.Conflict,typed
                ?"""{"type":"urn:eshop:product-deletion-conflict","detail":"商品仍有库存，不能删除，只能下架。"}"""
                :"""{"detail":"其它业务冲突"}"""));
            Assert.AreEqual(HttpMethod.Post,request.Method);Assert.IsNull(request.Content);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        using var client=new HttpClient(handler);var service=Create(client,new RefreshingIdentity());
        var error=await Assert.ThrowsExactlyAsync<ShopProductDeletionBlockedException>(()=>service.DeleteStoreProductAsync(12,77,CancellationToken.None));
        StringAssert.Contains(error.Message,"库存");
        await service.UnpublishStoreProductAsync(12,77,CancellationToken.None);
        Assert.EndsWith("/api/hosted-shops/12/api/catalog/items/77/unpublish",requests[1]);
        await service.PublishStoreProductAsync(12,77,CancellationToken.None);
        Assert.EndsWith("/api/hosted-shops/12/api/catalog/items/77/publish",requests[2]);
        typed=false;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>service.DeleteStoreProductAsync(12,77,CancellationToken.None));
        Assert.HasCount(4,requests);
    }
    [TestMethod]
    public async Task RejectedRequestRefreshesSessionAndReplaysPayloadOnlyOnce()
    {
        var identity = new RefreshingIdentity();
        var bodies = new List<string>();
        var tokens = new List<string?>();
        using var handler = new ResponseHandler(async request =>
        {
            tokens.Add(request.Headers.Authorization?.Parameter);
            bodies.Add(await request.Content!.ReadAsStringAsync(CancellationToken.None));
            return tokens.Count == 1 ? Json(HttpStatusCode.Forbidden, "") : Json(HttpStatusCode.Created, ShopJson);
        });
        using var client = new HttpClient(handler);
        await Create(client, identity).RegisterAsync(new("店铺", Guid.NewGuid(), 1, 1, 1, "shop", false, null, null, null, null), CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "old-session", "new-session" }, tokens);
        Assert.AreEqual(bodies[0], bodies[1]);
        Assert.AreEqual(1, identity.Refreshes);
    }

    [TestMethod]
    public async Task RepeatedUnauthorizedDoesNotLoopOrPretendItIsMissingPermission()
    {
        var calls = 0;
        var identity = new RefreshingIdentity();
        using var handler = new ResponseHandler(_ => { calls++; return Task.FromResult(Json(HttpStatusCode.Unauthorized, "")); });
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Create(client, identity).GetShopsAsync(CancellationToken.None));
        Assert.AreEqual(2, calls);
        Assert.AreEqual(1, identity.Refreshes);
        Assert.AreEqual("登录会话续期后仍未通过验证，请重新登录。", error.Message);
    }

    [TestMethod]
    public async Task UncertainServerFailureDoesNotReplayRegistration()
    {
        var calls = 0;
        var identity = new RefreshingIdentity();
        using var handler = new ResponseHandler(_ => { calls++; return Task.FromResult(Json(HttpStatusCode.InternalServerError, "")); });
        using var client = new HttpClient(handler);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Create(client, identity).RegisterAsync(new("店铺", Guid.NewGuid(), 1, 1, 1, "shop", false, null, null, null, null), CancellationToken.None));
        Assert.AreEqual(1, calls);
        Assert.AreEqual(0, identity.Refreshes);
    }

    [TestMethod]
    public async Task CustomerPasswordResetSendsTheSelectedAccountAndDoesNotRetryUncertainFailures()
    {
        var calls=0;
        using var handler=new ResponseHandler(async request=>
        {
            calls++;
            Assert.AreEqual("/platform-admin-api/api/platform/customers/accounts/customer-id/reset-password",request.RequestUri!.AbsolutePath);
            using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(CancellationToken.None));
            Assert.AreEqual("reauth-password",body.RootElement.GetProperty("AdminPassword").GetString());
            return Json(HttpStatusCode.ServiceUnavailable,"{}");
        });
        using var client=new HttpClient(handler);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>Create(client,new RefreshingIdentity()).ResetCustomerPasswordAsync("customer-id",new("reauth-password","客户核实身份"),CancellationToken.None));
        Assert.AreEqual(1,calls);
    }

    private sealed class RefreshingIdentity : IIdentityService
    {
        public int Refreshes { get; private set; }
        public Task RefreshSessionAsync() { Refreshes++; return Task.CompletedTask; }
        public Task<string> GetAuthTokenAsync() => Task.FromResult(Refreshes == 0 ? "old-session" : "new-session");
        public bool HasRegisteredAccountForMachine => true;
        public void MarkRegisteredAccountForMachine() { }
        public Task<bool> SignInAsync() => Task.FromResult(true);
        public Task<bool> SignInAsync(string userName, string password) => SignInAsync();
        public Task<bool> SignOutAsync() => Task.FromResult(true);
        public Task<eShop.ClientApp.Models.User.UserInfo> GetUserInfoAsync() => Task.FromResult(eShop.ClientApp.Models.User.UserInfo.Default);
        public Task<bool> SendHeartbeatAsync(string? errorReport = null, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    [TestMethod]
    public async Task AutomaticCheckUsesAuthenticatedEndpointAndReadsFieldIssues()
    {
        using var handler=new ResponseHandler(request=>
        {
            Assert.AreEqual("/platform-admin-api/api/shop-applications/validate",request.RequestUri!.AbsolutePath);
            Assert.AreEqual(HttpMethod.Post,request.Method);Assert.AreEqual("Bearer",request.Headers.Authorization?.Scheme);
            return Task.FromResult(Json(HttpStatusCode.OK,"""{"issues":[{"field":"Phone","code":"phone.format","message":"电话格式有误","severity":"error"}]}"""));
        });
        using var client=new HttpClient(handler);var identity=new IdentityMockService();await identity.SignInAsync();
        var result=await Create(client,identity).CheckApplicationAsync(new(new(Guid.NewGuid())),CancellationToken.None);
        Assert.AreEqual("Phone",result.Issues.Single().Field);Assert.AreEqual("电话格式有误",result.Issues.Single().Message);
    }
    [TestMethod]
    public async Task SubmitValidationProblemPreservesStructuredFieldMessages()
    {
        using var handler=new ResponseHandler(_=>Task.FromResult(Json(HttpStatusCode.BadRequest,"""{"detail":"需要修改","issues":[{"field":"Phone","code":"phone.format","message":"电话格式有误","severity":"error"}]}""")));
        using var client=new HttpClient(handler);var identity=new IdentityMockService();await identity.SignInAsync();
        var error=await Assert.ThrowsExactlyAsync<ShopApplicationValidationException>(()=>Create(client,identity).SubmitApplicationAsync(new(Guid.NewGuid(),"店铺","联系人","bad",""),CancellationToken.None));
        Assert.AreEqual("Phone",error.Issues.Single().Field);Assert.AreEqual("电话格式有误",error.Message);
    }
    [TestMethod]
    public async Task ApplicantAndReviewUseSeparateEndpoints()
    {
        var calls = new List<string>();
        using var handler = new ResponseHandler(request =>
        {
            calls.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(HttpStatusCode.OK, "[]"));
        });
        using var client = new HttpClient(handler);
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        var service = Create(client, identity);
        await service.GetApplicationsAsync(false, CancellationToken.None);
        await service.GetApplicationsAsync(true, CancellationToken.None);
        Assert.AreEqual("/platform-admin-api/api/shop-applications", calls[0]);
        Assert.AreEqual("/platform-admin-api/api/platform/shop-applications", calls[1]);
    }

    [TestMethod]
    public async Task RegistrationUsesGatewayPrefixBearerAndExpectedPayload()
    {
        using var handler = new ResponseHandler(async request =>
        {
            Assert.AreEqual("https://gateway.example/platform-admin-api/api/platform/shops", request.RequestUri?.ToString());
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("Bearer", request.Headers.Authorization?.Scheme);
            Assert.IsFalse(string.IsNullOrEmpty(request.Headers.Authorization?.Parameter));
            Assert.AreEqual("test-machine-001", request.Headers.GetValues("X-Machine-Id").Single());
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(CancellationToken.None));
            Assert.AreEqual("测试分店", body.RootElement.GetProperty("Name").GetString());
            Assert.AreEqual(3, body.RootElement.GetProperty("StorageId").GetInt32());
            return Json(HttpStatusCode.Created, ShopJson);
        });
        using var client = new HttpClient(handler);
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        var service = Create(client, identity);
        var shop = await service.RegisterAsync(new RegisterShopRequest("测试分店", Guid.NewGuid(), 1, 3, 2,
            "test-shop", false, null, null, null, null), CancellationToken.None);
        Assert.AreEqual(12, shop.Id);
        Assert.AreEqual((byte)0, shop.DatabaseProvisioningStatus);
    }

    [TestMethod]
    public async Task ProvisionAccepts202EvenWhenReportedStatusIsStillZero()
    {
        using var handler = new ResponseHandler(request =>
        {
            Assert.AreEqual("/platform-admin-api/api/platform/shops/12/provision", request.RequestUri?.AbsolutePath);
            Assert.AreEqual(HttpMethod.Post, request.Method);
            return Task.FromResult(Json(HttpStatusCode.Accepted, """{"shopId":12,"status":0,"started":true,"message":"已启动"}"""));
        });
        using var client = new HttpClient(handler);
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        var result = await Create(client, identity).ProvisionAsync(12, CancellationToken.None);
        Assert.IsTrue(result.Started);
        Assert.AreEqual((byte)0, result.Status);
    }

    [TestMethod]
    public async Task BackendValidationMessageIsShown()
    {
        using var handler = new ResponseHandler(_ => Task.FromResult(Json(HttpStatusCode.Conflict,
            """{"detail":"店铺 URL 已被使用。"}""")));
        using var client = new HttpClient(handler);
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Create(client, identity).GetShopAsync(12, CancellationToken.None));
        Assert.AreEqual("店铺 URL 已被使用。", exception.Message);
    }

    [TestMethod]
    public async Task ForbiddenResponseExplainsPermissionsInsteadOfRequestingLogin()
    {
        using var handler = new ResponseHandler(_ => Task.FromResult(Json(HttpStatusCode.Forbidden, "")));
        using var client = new HttpClient(handler);
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => Create(client, identity).GetShopsAsync(CancellationToken.None));
        Assert.AreEqual("当前账号未通过平台管理权限检查，请核对管理员人员关联及其有效权限。", exception.Message);
    }

    [TestMethod]
    public async Task MissingAdministratorBindingShowsBackendExplanation()
    {
        using var handler = new ResponseHandler(_ => Task.FromResult(Json(HttpStatusCode.Forbidden,
            """{"detail":"管理员尚未关联平台人员，重新登录不能修复。","code":"platform_admin.person_binding_missing"}""")));
        using var client = new HttpClient(handler);
        var identity = new IdentityMockService();
        await identity.SignInAsync();
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Create(client, identity).GetShopsAsync(CancellationToken.None));
        Assert.AreEqual("管理员尚未关联平台人员，重新登录不能修复。", error.Message);
    }

    [TestMethod]
    public async Task CommonDownloadUsesSharedEndpointsAndReusesLocalCacheWithoutCredentials()
    {
        var root=Path.Combine(Path.GetTempPath(),"eshop-common-service-"+Guid.NewGuid().ToString("N"));
        try
        {
            var content=Encoding.UTF8.GetBytes("shared binary");var sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)).ToLowerInvariant();
            var release=new eShop.SelfHosting.InstallationRelease(new string('a',64),"2.1.0","common.zip",sha,content.Length);
            var binaries=0;var metadata=0;var identity=new RefreshingIdentity();
            using var handler=new ResponseHandler(request=>
            {
                Assert.IsNull(request.Headers.Authorization);
                if(request.RequestUri!.AbsolutePath.EndsWith("/releases/current"))
                {metadata++;return Task.FromResult(Json(HttpStatusCode.OK,JsonSerializer.Serialize(release)));}
                Assert.EndsWith("/releases/"+release.Id+"/package",request.RequestUri.AbsolutePath);
                binaries++;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(content)});
            });
            using var client=new HttpClient(handler);
            var service=new ShopRegistrationService(client,new MockSettingsService{GatewayCatalogEndpointBase="https://gateway.example"},identity,new InstallationPackageCache(root));
            var first=await service.DownloadCommonInstallationAsync(CancellationToken.None);
            var second=await service.DownloadCommonInstallationAsync(CancellationToken.None);
            Assert.IsFalse(first.FromCache);Assert.IsTrue(second.FromCache);
            Assert.AreEqual(2,metadata);Assert.AreEqual(1,binaries);Assert.AreEqual(0,identity.Refreshes);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    private const string ShopJson = """{"id":12,"name":"测试分店","ownerId":1,"shopInstanceKey":"00000000-0000-0000-0000-000000000001","databaseName":null,"databaseProvisioningStatus":0,"isRegistered":true}""";
    private static ShopRegistrationService Create(HttpClient client, IIdentityService identity)
        => new(client, new MockSettingsService { GatewayCatalogEndpointBase = "https://gateway.example/" }, identity);
    private static HttpResponseMessage Json(HttpStatusCode status, string json)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class ResponseHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request);
    }
}
