#nullable enable
namespace eShop.ClientApp.Services.Images;

public interface IImagePreparationService
{
    IReadOnlyList<ImageSpecification> Specifications { get; }

    Task<PreparedImage?> PickAndPrepareAsync(
        ImageOwnerType ownerType,
        int ownerId,
        ImageSize size,
        CancellationToken cancellationToken = default);

    // Use this for output from a cropper/editor that has already applied the selected specification.
    Task<PreparedImage> PackageResizedAsync(
        ImageOwnerType ownerType,
        int ownerId,
        ImageSize size,
        Stream content,
        CancellationToken cancellationToken = default);
}
