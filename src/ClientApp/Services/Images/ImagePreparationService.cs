#nullable enable
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Maui.Media;
using Microsoft.Maui.Storage;

namespace eShop.ClientApp.Services.Images;

public sealed class ImagePreparationService(IMediaPicker mediaPicker) : IImagePreparationService
{
    private const int MaximumPreparedFileSize = 25 * 1024 * 1024;

    public IReadOnlyList<ImageSpecification> Specifications => ImageSpecifications.All;

    public async Task<PreparedImage?> PickAndPrepareAsync(
        ImageOwnerType ownerType,
        int ownerId,
        ImageSize size,
        CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerType, ownerId);
        cancellationToken.ThrowIfCancellationRequested();

        var specification = ImageSpecifications.Get(size);
        var files = await mediaPicker.PickPhotosAsync(
            new MediaPickerOptions
            {
                Title = $"选择{specification.DisplayName}",
                MaximumWidth = specification.MaximumWidth,
                MaximumHeight = specification.MaximumHeight,
                CompressionQuality = specification.CompressionQuality,
                SelectionLimit = 1,
                RotateImage = true,
                PreserveMetaData = false
            });
        var file = files.FirstOrDefault();

        return file is null
            ? null
            : await PackagePickedFileAsync(ownerType, ownerId, size, file, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PreparedImage> PackageResizedAsync(
        ImageOwnerType ownerType,
        int ownerId,
        ImageSize size,
        Stream content,
        CancellationToken cancellationToken = default)
    {
        var ownerSegment = GetOwnerSegment(ownerType);
        ValidateOwner(ownerType, ownerId);
        ArgumentNullException.ThrowIfNull(content);

        if (!content.CanRead)
        {
            throw new ArgumentException("图片流必须可读。", nameof(content));
        }

        var bytes = await ReadWithLimitAsync(content, cancellationToken).ConfigureAwait(false);
        var imageType = DetectImageType(bytes);
        var specification = ImageSpecifications.Get(size);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var ownerIdSegment = ownerId.ToString("D10", CultureInfo.InvariantCulture);
        var objectKey = $"{ownerSegment}/{ownerIdSegment}/{specification.KeySegment}-{hash[..24]}.{imageType.Extension}";
        var fileName = $"{ownerIdSegment}-{specification.KeySegment}-{hash[..12]}.{imageType.Extension}";

        return new PreparedImage(
            ownerType,
            ownerId,
            size,
            objectKey,
            fileName,
            imageType.ContentType,
            bytes);
    }

    private async Task<PreparedImage> PackagePickedFileAsync(
        ImageOwnerType ownerType,
        int ownerId,
        ImageSize size,
        FileResult file,
        CancellationToken cancellationToken)
    {
        await using var source = await file.OpenReadAsync().ConfigureAwait(false);
        return await PackageResizedAsync(ownerType, ownerId, size, source, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateOwner(ImageOwnerType ownerType, int ownerId)
    {
        _ = GetOwnerSegment(ownerType);

        if (ownerId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ownerId), "图片所属对象必须先保存并取得有效 ID。");
        }
    }

    private static string GetOwnerSegment(ImageOwnerType ownerType) => ownerType switch
    {
        ImageOwnerType.Product => "products",
        ImageOwnerType.Shop => "shops",
        _ => throw new ArgumentOutOfRangeException(nameof(ownerType), ownerType, "不支持的图片所属类型。")
    };

    private static async Task<byte[]> ReadWithLimitAsync(Stream source, CancellationToken cancellationToken)
    {
        using var destination = new MemoryStream();
        var buffer = new byte[81920];

        while (true)
        {
            var bytesRead = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                break;
            }

            if (destination.Length + bytesRead > MaximumPreparedFileSize)
            {
                throw new InvalidDataException("处理后的图片不能超过 25 MB。");
            }

            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
        }

        return destination.ToArray();
    }

    private static (string ContentType, string Extension) DetectImageType(ReadOnlySpan<byte> content)
    {
        if (content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF)
        {
            return ("image/jpeg", "jpg");
        }

        if (content.Length >= 8 &&
            content[0] == 0x89 && content[1] == 0x50 && content[2] == 0x4E && content[3] == 0x47 &&
            content[4] == 0x0D && content[5] == 0x0A && content[6] == 0x1A && content[7] == 0x0A)
        {
            return ("image/png", "png");
        }

        if (content.Length >= 12 && content[..4].SequenceEqual("RIFF"u8) && content.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return ("image/webp", "webp");
        }

        if (content.Length >= 6 &&
            (content[..6].SequenceEqual("GIF87a"u8) || content[..6].SequenceEqual("GIF89a"u8)))
        {
            return ("image/gif", "gif");
        }

        if (content.Length >= 2 && content[..2].SequenceEqual("BM"u8))
        {
            return ("image/bmp", "bmp");
        }

        throw new InvalidDataException("只支持 JPEG、PNG、WebP、GIF 或 BMP 图片。");
    }
}
