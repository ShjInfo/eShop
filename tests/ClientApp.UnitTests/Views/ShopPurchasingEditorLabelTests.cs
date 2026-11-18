using System.Globalization;
using System.Net;
using System.Reflection;
using ClientApp.UnitTests.Mocks;
using ClientApp.UnitTests.ViewModels;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Views;
using eShop.Shop.API;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;

namespace ClientApp.UnitTests.Views;

[TestClass, DoNotParallelize]
public sealed partial class ShopPurchasingEditorLabelTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task FilledNumericFieldsKeepVisibleLabelsAcrossPurchasingEditors()
    {
        var previous = DispatcherProvider.Current;
        DispatcherProvider.SetCurrent(new InlineDispatcherProvider());
        try
        {
            using var client = new HttpClient(new OptionsHandler());
            var service = new ShopRegistrationService(client,
                new MockSettingsService { GatewayCatalogEndpointBase = "http://localhost" }, new ApplicationStatusTestIdentity());
            var page = new ShopPurchasingView(service, null!);
            Field("_shop").SetValue(page, new ShopOperationsTarget(1, "测试店", true));
            var editor = (Layout)Field("_editor").GetValue(page)!;
            var orderLine = new ShopPurchaseOrderLine(10, Guid.Empty, 1, null, "测试商品", null, 10, 4, 11.3m,
                0.13m, 13, 0, 113, null);
            var order = new ShopPurchaseOrder(1, Guid.Empty, "TEST-PO", 1, "测试供应商", 1, "测试仓", 0,
                "草稿", "CNY", new DateOnly(2026, 1, 1), null, 100, 13, 113, null, 1, default, null, [orderLine]);
            var ct = TestContext.CancellationToken;

            await (Task)Method("EditPurchaseAsync").Invoke(page, [order, ct])!;
            AssertLabeled(editor, "PurchaseQuantity0", "采购数量", 10);
            AssertLabeled(editor, "PurchaseUnitPrice0", "含税单价", 11.3m);
            AssertLabeled(editor, "PurchaseTaxRate0", "税率（%，例如 13 表示 13%）", 13);
            AssertLabeled(editor, "PurchaseDiscount0", "折扣金额", 0);

            await (Task)Method("OpenReceiptEditorAsync").Invoke(page, [order, ct])!;
            AssertLabeled(editor, "ReceiptQuantity10", "收货数量 · 测试商品 · 剩余 6", 4);
            var receiptLine = new ShopGoodsReceiptLine(20, Guid.Empty, 10, 1, 4, 10, 0.13m, 5.2m, 45.2m, null, null, null);
            var receipt = new ShopGoodsReceipt(1, Guid.Empty, "TEST-GR", 1, 1, 1, 1, default,
                40, 5.2m, 45.2m, Guid.Empty, default, 3, 2, [receiptLine], null);
            Method("OpenReturnEditor").Invoke(page, [receipt]);
            AssertLabeled(editor, "ReturnQuantity20", "退货数量 · 商品 #1 · 原收货 4", 1);

            await (Task)Method("EditStockAsync").Invoke(page, [true, ct])!;
            AssertLabeled(editor, "StocktakeQuantity0", "实盘数量", 9);
            AssertLabeled(editor, "StocktakeGainCost0", "盘盈单位成本（建议填写）", 10);

            await (Task)Method("EditStockAsync").Invoke(page, [false, ct])!;
            AssertLabeled(editor, "TransferQuantity0", "调拨数量", 2);
        }
        finally
        {
            DispatcherProvider.SetCurrent(previous);
        }
    }

    private static void AssertLabeled(Layout editor, string id, string title, decimal number)
    {
        var input = Walk(editor).OfType<Entry>().Single(entry => entry.AutomationId == id);
        var formatted = number.ToString("0.####", CultureInfo.CurrentCulture);
        if (!string.IsNullOrEmpty(input.Text))
            Assert.AreEqual(formatted, input.Text);
        input.Text = formatted;
        var layout = (Layout)input.Parent;
        var label = (Label)layout.Children[layout.Children.IndexOf(input) - 1];
        Assert.AreEqual(id + "Label", label.AutomationId);
        Assert.AreEqual(title, label.Text);
        Assert.IsTrue(label.IsVisible);
        Assert.AreEqual(title, SemanticProperties.GetDescription(input));
    }

    private static IEnumerable<IVisualTreeElement> Walk(IVisualTreeElement root) =>
        new[] { root }.Concat(root.GetVisualChildren().SelectMany(Walk));
    private static FieldInfo Field(string name) => typeof(ShopPurchasingView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static MethodInfo Method(string name) => typeof(ShopPurchasingView).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private sealed class OptionsHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"pageIndex":0,"pageSize":100,"hasMore":false,"basis":"","data":[{"id":1,"name":"测试选项"}]}""")
            });
    }

    private sealed class InlineDispatcherProvider : IDispatcherProvider
    {
        public IDispatcher GetForCurrentThread() => new InlineDispatcher();
    }

    private sealed class InlineDispatcher : IDispatcher
    {
        public bool IsDispatchRequired => false;
        public bool Dispatch(Action action) { action(); return true; }
        public bool DispatchDelayed(TimeSpan delay, Action action) { action(); return true; }
        public IDispatcherTimer CreateTimer() => throw new NotSupportedException();
    }
}

