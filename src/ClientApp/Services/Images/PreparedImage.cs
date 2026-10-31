namespace eShop.ClientApp.Services.Images;

public sealed record PreparedImage(
    ImageOwnerType OwnerType,
    int OwnerId,
    ImageSize Size,
    string ObjectKey,
    string FileName,
    string ContentType,
    byte[] Content)
{
    public long Length => Content.LongLength;

    public Stream OpenReadStream() => new MemoryStream(Content, writable: false);
}
