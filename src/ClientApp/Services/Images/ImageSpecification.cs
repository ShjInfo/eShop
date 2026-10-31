namespace eShop.ClientApp.Services.Images;

public sealed record ImageSpecification(
    ImageSize Size,
    string DisplayName,
    string KeySegment,
    int? MaximumWidth,
    int? MaximumHeight,
    int CompressionQuality);
