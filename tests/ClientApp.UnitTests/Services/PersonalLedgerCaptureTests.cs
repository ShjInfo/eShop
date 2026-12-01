using System.Security.Cryptography;
using System.Text.Json;
using eShop.ClientApp.Services.PersonalLedger;
using SkiaSharp;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class PersonalLedgerCaptureTests
{
    [TestMethod]
    public void AmountExpressionsRespectPrecedenceBracketsUnarySignsAndCentRounding()
    {
        Assert.AreEqual(45.5m, LedgerAmountExpression.Evaluate("12.5×3+8"));
        Assert.AreEqual(20m, LedgerAmountExpression.Evaluate("（100-20）÷4"));
        Assert.AreEqual(9m, LedgerAmountExpression.Evaluate("1 + 2 * (3 + 1)"));
        Assert.AreEqual(8m, LedgerAmountExpression.Evaluate("10 + -2"));
        Assert.AreEqual(.33m, LedgerAmountExpression.Evaluate("1/3"));
        Assert.AreEqual(1.01m, LedgerAmountExpression.Evaluate("1.005"));
        Assert.ThrowsExactly<FormatException>(() => LedgerAmountExpression.Evaluate("1/0"));
        Assert.ThrowsExactly<FormatException>(() => LedgerAmountExpression.Evaluate("(1+2"));
        Assert.ThrowsExactly<FormatException>(() => LedgerAmountExpression.Evaluate("2(3)"));
        Assert.ThrowsExactly<FormatException>(() => LedgerAmountExpression.Evaluate("1;Process.Start()"));
        Assert.ThrowsExactly<FormatException>(() => LedgerAmountExpression.Evaluate("79228162514264337593543950335*2"));
    }

    [TestMethod]
    public void CropKeepsSelectedRegionAndReducesPixelsAndJpegSize()
    {
        using var source = new SKBitmap(2400, 1600);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.Red);
            using var paint = new SKPaint { Color = SKColors.Blue };
            canvas.DrawRect(new SKRect(1200, 0, 2400, 1600), paint);
        }
        using var image = SKImage.FromBitmap(source); using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = LedgerPhotoCropper.Crop(encoded.ToArray(), new(.5, 0, 1, 1), maximumEdge: 800);
        using var cropped = SKBitmap.Decode(bytes);
        Assert.AreEqual(600, cropped.Width); Assert.AreEqual(800, cropped.Height);
        var center = cropped.GetPixel(300, 400);
        Assert.IsTrue(center.Blue > 200 && center.Red < 30);
        Assert.IsTrue(bytes.Length < 100000);
        Assert.ThrowsExactly<FormatException>(() => LedgerPhotoCropper.Crop(encoded.ToArray(), new(.9, 0, .1, 1)));
    }

    [TestMethod]
    public async Task ReceiptPhotosAreAccountScopedValidatedEncryptedAndStructurallyEqualAfterSync()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "ledger-photo-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var bitmap = new SKBitmap(64, 48); using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 80);
            var photos = new LedgerPhotoStore(root);
            var attachment = await photos.AddAsync("account-a", new MemoryStream(encoded.ToArray()), "receipt.jpg");
            Assert.IsTrue(photos.Exists("account-a", attachment)); Assert.IsFalse(photos.Exists("account-b", attachment));
            var key = LedgerSyncCrypto.Key(LedgerSyncCrypto.CreatePairingKey(), "account-a");
            var packet = LedgerSyncCrypto.EncryptPhoto(await photos.ReadAsync("account-a", attachment), key);
            var received = LedgerSyncCrypto.DecryptPhoto(packet, key);
            Assert.AreEqual(attachment, received.Attachment);
            await photos.SaveAsync("account-b", received);
            Assert.IsTrue(photos.Exists("account-b", attachment));
            var entry = new LedgerEntry { Amount = 20, Attachments = [attachment] };
            var restored = JsonSerializer.Deserialize<LedgerEntry>(JsonSerializer.Serialize(entry));
            Assert.AreEqual(entry, restored);
            Assert.AreEqual(entry.GetHashCode(), restored.GetHashCode());
            var records = LedgerSyncMerge.Merge([new(entry.Id, entry, new() { ["a"] = 1 })], [new(entry.Id, restored, new() { ["a"] = 1 })]);
            Assert.HasCount(1, records);
            packet[^1] ^= 1;
            Assert.ThrowsExactly<AuthenticationTagMismatchException>(() => LedgerSyncCrypto.DecryptPhoto(packet, key));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
