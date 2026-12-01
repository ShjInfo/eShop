using SkiaSharp;

namespace eShop.ClientApp.Services.PersonalLedger;

public readonly record struct LedgerCrop(double Left, double Top, double Right, double Bottom)
{
    public void Validate()
    {
        if (!double.IsFinite(Left) || !double.IsFinite(Top) || !double.IsFinite(Right) || !double.IsFinite(Bottom) ||
            Left < 0 || Top < 0 || Right > 1 || Bottom > 1 || Right - Left < .01 || Bottom - Top < .01)
            throw new FormatException("请选取有效的照片范围。");
    }
}

public static class LedgerPhotoCropper
{
    public static (int Width, int Height) Size(byte[] bytes)
    {
        if (bytes.Length > 20 * 1024 * 1024) throw new FormatException("照片超过 20 MB，请先压缩后选择。");
        using var data = SKData.CreateCopy(bytes); using var codec = SKCodec.Create(data);
        if (codec is null || codec.Info.Width < 1 || codec.Info.Height < 1 || (long)codec.Info.Width * codec.Info.Height > 40_000_000)
            throw new FormatException("照片格式或尺寸不受支持，请选择 4000 万像素以内的照片。");
        return (codec.Info.Width, codec.Info.Height);
    }
    public static byte[] Crop(byte[] bytes, LedgerCrop selection, int maximumEdge = 1800, int quality = 82)
    {
        selection.Validate(); var size = Size(bytes);
        if (maximumEdge is < 400 or > 2400 || quality is < 40 or > 95) throw new FormatException("照片处理参数无效。");
        int left = Math.Clamp((int)Math.Floor(selection.Left * size.Width), 0, size.Width - 1);
        int top = Math.Clamp((int)Math.Floor(selection.Top * size.Height), 0, size.Height - 1);
        int right = Math.Clamp((int)Math.Ceiling(selection.Right * size.Width), left + 1, size.Width);
        int bottom = Math.Clamp((int)Math.Ceiling(selection.Bottom * size.Height), top + 1, size.Height);
        double ratio = Math.Min(1, (double)maximumEdge / Math.Max(right - left, bottom - top));
        int width = Math.Max(1, (int)Math.Round((right - left) * ratio)), height = Math.Max(1, (int)Math.Round((bottom - top) * ratio));
        using var source = SKBitmap.Decode(bytes) ?? throw new FormatException("照片无法解码。");
        using var destination = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(destination))
        {
            canvas.Clear(SKColors.White);
            using var image = SKImage.FromBitmap(source);
            canvas.DrawImage(image, new SKRect(left, top, right, bottom), new SKRect(0, 0, width, height),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        using var output = SKImage.FromBitmap(destination); using var encoded = output.Encode(SKEncodedImageFormat.Jpeg, quality);
        if (encoded is null || encoded.Size > LedgerAttachment.MaxBytes) throw new FormatException("裁剪后的照片仍超过 4 MB，请缩小范围或调低质量。");
        return encoded.ToArray();
    }
}
