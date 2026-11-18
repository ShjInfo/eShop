using System.Net;
using ClientApp.UnitTests.Mocks;
using ClientApp.UnitTests.ViewModels;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Views;
using eShop.Shop.API;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;

namespace ClientApp.UnitTests.Views;

public sealed partial class ShopPurchasingEditorLabelTests
{
    [TestMethod]
    public async Task ExpiryEditorShowsDefaultAndCalculatesFromProductionDate()
    {
        var previous = DispatcherProvider.Current;
        DispatcherProvider.SetCurrent(new InlineDispatcherProvider());
        try
        {
            using var client = new HttpClient(new ExpirySettingsHandler());
            var service = new ShopRegistrationService(client,
                new MockSettingsService { GatewayCatalogEndpointBase = "http://localhost" }, new ApplicationStatusTestIdentity());
            var page = new ShopPurchasingView(service, null!);
            Field("_shop").SetValue(page, new ShopOperationsTarget(1, "测试店", true));
            Field("_capabilities").SetValue(page, new ShopCapabilitiesDto(21, 21, 0, true, true, "Owner"));
            var line = new ShopPurchaseOrderLine(10, Guid.Empty, 1, null, "测试商品", null, 10, 0, 11.3m,
                0.13m, 13, 0, 113, null);
            var order = new ShopPurchaseOrder(1, Guid.Empty, "TEST-PO", 1, "测试供应商", 1, "测试仓", 0,
                "草稿", "CNY", new DateOnly(2026, 1, 1), null, 100, 13, 113, null, 1, default, null, [line]);
            await (Task)Method("OpenReceiptEditorAsync").Invoke(page, [order, TestContext.CancellationToken])!;

            var editor = (Layout)Field("_editor").GetValue(page)!;
            var fields = Walk(editor).OfType<Entry>().ToArray();
            Assert.AreEqual("10", fields.Single(entry => entry.Placeholder == "保质期天数").Text);
            Assert.IsTrue(fields.Any(entry => entry.Placeholder?.Contains("有效期 yyyy-MM-dd（必填") == true));
            fields.Single(entry => entry.Placeholder == "生产日期 yyyy-MM-dd（可选）").Text = "2026-11-12";
            Assert.IsTrue(Walk(editor).OfType<Label>().Any(label => label.Text == "计算有效期：2026-11-22"));
        }
        finally
        {
            DispatcherProvider.SetCurrent(previous);
        }
    }

    private sealed class ExpirySettingsHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"isPerishable":true,"shelfLifeDays":10,"expiryWarningDays":30,"expiryCriticalDays":7}""")
            });
    }
}
