using System.Reflection;
using eShop.ClientApp.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class ShopPaymentQrViewModelTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task UploadIsBoundedAndClearedWhenSelectionChanges()
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var formType = typeof(PlatformShopListViewModel).Assembly.GetType(
            "eShop.ClientApp.ViewModels.ShopPaymentQrViewModel", throwOnError: true)!;
        var form = Activator.CreateInstance(formType, nonPublic: true)!;
        var newKey = formType.GetProperty("NewKey", members)!;
        var loadImage = formType.GetMethod("LoadImageAsync", members)!;
        var initial = (Guid)newKey.GetValue(form)!;
        using var valid = new MemoryStream(Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1sAAAAASUVORK5CYII="));
        await (Task)loadImage.Invoke(form, [valid, TestContext.CancellationToken])!;
        Assert.AreEqual("image/png", formType.GetProperty("Mime", members)!.GetValue(form));
        var request = formType.GetMethod("Request", members)!.Invoke(
            form, ["QR", "Bank", "Fixture", "1234", 1L, true])!;
        Assert.AreEqual(initial, (Guid)request.GetType().GetProperty("QrKey", members)!.GetValue(request)!);
        using var oversized = new MemoryStream(new byte[256 * 1024 + 1]);
        await Assert.ThrowsExactlyAsync<FormatException>(async () =>
            await (Task)loadImage.Invoke(form, [oversized, TestContext.CancellationToken])!);
        formType.GetMethod("Select", members)!.Invoke(form, [null]);
        Assert.IsNull(formType.GetProperty("Image", members)!.GetValue(form));
        Assert.AreNotEqual(initial, (Guid)newKey.GetValue(form)!);
    }
}
