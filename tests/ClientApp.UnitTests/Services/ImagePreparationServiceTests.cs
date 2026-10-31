using eShop.ClientApp.Services.Images;
using Microsoft.Maui.Media;
using Microsoft.Maui.Storage;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class ImagePreparationServiceTests
{
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public TestContext TestContext { get; set; }

    [TestMethod]
    public async Task PickAndPrepareAsyncUsesSelectedCatalogSpecification()
    {
        var picker = new FakeMediaPicker();
        var service = new ImagePreparationService(picker);

        var result = await service.PickAndPrepareAsync(
            ImageOwnerType.Product,
            42,
            ImageSize.Catalog,
            TestContext.CancellationToken);

        Assert.IsNull(result);
        Assert.AreEqual(640, picker.LastOptions?.MaximumWidth);
        Assert.AreEqual(640, picker.LastOptions?.MaximumHeight);
        Assert.AreEqual(85, picker.LastOptions?.CompressionQuality);
        Assert.AreEqual(1, picker.LastOptions?.SelectionLimit);
        Assert.IsTrue(picker.LastOptions?.RotateImage ?? false);
        Assert.IsFalse(picker.LastOptions?.PreserveMetaData ?? true);
    }

    [TestMethod]
    public async Task PackageResizedAsyncProducesStableProductObjectKey()
    {
        var service = new ImagePreparationService(new FakeMediaPicker());

        var first = await service.PackageResizedAsync(
            ImageOwnerType.Product,
            7,
            ImageSize.Thumbnail,
            new MemoryStream(PngHeader),
            TestContext.CancellationToken);
        var second = await service.PackageResizedAsync(
            ImageOwnerType.Product,
            7,
            ImageSize.Thumbnail,
            new MemoryStream(PngHeader),
            TestContext.CancellationToken);

        Assert.AreEqual(first.ObjectKey, second.ObjectKey);
        Assert.AreEqual("image/png", first.ContentType);
        Assert.AreEqual(ImageOwnerType.Product, first.OwnerType);
        Assert.AreEqual(7, first.OwnerId);
        Assert.StartsWith("products/0000000007/thumbnail-", first.ObjectKey);
        Assert.EndsWith(".png", first.ObjectKey);
    }

    [TestMethod]
    public async Task PackageResizedAsyncCreatesShopObjectKeyForBranchImage()
    {
        var service = new ImagePreparationService(new FakeMediaPicker());

        var result = await service.PackageResizedAsync(
            ImageOwnerType.Shop,
            42,
            ImageSize.Thumbnail,
            new MemoryStream(PngHeader),
            TestContext.CancellationToken);

        Assert.AreEqual(ImageOwnerType.Shop, result.OwnerType);
        Assert.AreEqual(42, result.OwnerId);
        Assert.StartsWith("shops/0000000042/thumbnail-", result.ObjectKey);
        Assert.EndsWith(".png", result.ObjectKey);
    }

    private sealed class FakeMediaPicker : IMediaPicker
    {
        public bool IsCaptureSupported => false;

        public MediaPickerOptions? LastOptions { get; private set; }

        public Task<FileResult?> PickPhotoAsync(MediaPickerOptions? options = null)
        {
            LastOptions = options;
            return Task.FromResult<FileResult?>(null);
        }

        public Task<List<FileResult>> PickPhotosAsync(MediaPickerOptions? options = null) =>
            CaptureOptions(options);

        public Task<FileResult?> CapturePhotoAsync(MediaPickerOptions? options = null) =>
            Task.FromResult<FileResult?>(null);

        public Task<FileResult?> PickVideoAsync(MediaPickerOptions? options = null) =>
            Task.FromResult<FileResult?>(null);

        public Task<List<FileResult>> PickVideosAsync(MediaPickerOptions? options = null) =>
            Task.FromResult(new List<FileResult>());

        public Task<FileResult?> CaptureVideoAsync(MediaPickerOptions? options = null) =>
            Task.FromResult<FileResult?>(null);

        private Task<List<FileResult>> CaptureOptions(MediaPickerOptions? options)
        {
            LastOptions = options;
            return Task.FromResult(new List<FileResult>());
        }
    }
}
