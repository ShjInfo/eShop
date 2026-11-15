#nullable enable
using eShop.Shop.API;

namespace eShop.ClientApp.ViewModels;

internal sealed class ShopPaymentQrViewModel
{
    internal Guid NewKey { get; private set; } = Guid.NewGuid();
    internal PosQr? Selected { get; private set; }
    internal byte[]? Image { get; private set; }
    internal string? Mime { get; private set; }

    internal void Select(PosQr? qr)
    {
        Selected = qr;
        NewKey = Guid.NewGuid();
        Image = null;
        Mime = null;
    }

    internal async Task LoadImageAsync(Stream source, CancellationToken ct)
    {
        const int limit = 256 * 1024;
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await source.ReadAsync(chunk.AsMemory(), ct)) != 0)
        {
            if (buffer.Length + read > limit)
                throw new FormatException("图片最大 256 KB。");
            buffer.Write(chunk, 0, read);
        }
        var data = buffer.ToArray();
        if (data.Length < 24)
            throw new FormatException("请选择有效的 PNG 或 JPEG 图片。");
        var mime = data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            ? "image/png" : data.AsSpan(0, 3).SequenceEqual(new byte[] { 255, 216, 255 })
                ? "image/jpeg" : throw new FormatException("仅支持 PNG 和 JPEG。");
        Image = data;
        Mime = mime;
    }

    internal PosQrWrite Request(string name, string provider, string merchant, string mask, long account, bool isDefault)
    {
        if (Selected is null && Image is null)
            throw new FormatException("请上传商户收款码图片。");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(merchant) ||
            mask.Trim().Length != 4 || !mask.Trim().All(char.IsAsciiDigit) || account <= 0)
            throw new FormatException("请填写名称、商户名、账户末四位，并选择银行账户。");
        return new(Selected?.QrKey ?? NewKey, name, provider, merchant, mask, account, Image, Mime,
            isDefault, Selected?.IsActive ?? true, Selected?.RowVersion ?? 0);
    }
}
