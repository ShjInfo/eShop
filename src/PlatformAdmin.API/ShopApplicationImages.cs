using System.Buffers.Binary;
using System.Security.Claims;
using System.Security.Cryptography;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public static class ShopApplicationImageValidation
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public static void Validate(ShopApplicationImage? image)
    {
        if (image is null) return;
        var name = image.FileName;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(char.IsControl)
            || name.IndexOfAny(['/', '\\']) >= 0)
            throw new ShopRegistrationException("图片文件名无效（最多 200 字）。",400);
        if (image.Content is not { Length: > 0 and <= MaxBytes })
            throw new ShopRegistrationException("每张图片不能超过 5 MB。",400);
        var bytes = image.Content.AsSpan();
        var extension = Path.GetExtension(name).ToLowerInvariant();
        int width = 0, height = 0;
        if (extension == ".png" && bytes.Length >= 45 && bytes[..8].SequenceEqual(new byte[] {137,80,78,71,13,10,26,10})
            && bytes.Slice(12,4).SequenceEqual("IHDR"u8) && bytes.Slice(bytes.Length-8,4).SequenceEqual("IEND"u8))
        {
            width = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(16,4));
            height = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(20,4));
        }
        else if (extension is ".jpg" or ".jpeg" && bytes.Length >= 4 && bytes[0] == 255 && bytes[1] == 216
            && bytes[^2] == 255 && bytes[^1] == 217)
        {
            var offset = 2;
            while (offset + 4 <= bytes.Length)
            {
                if (bytes[offset++] != 255) break;
                while (offset < bytes.Length && bytes[offset] == 255) offset++;
                if (offset >= bytes.Length) break;
                var marker = bytes[offset++];
                if (marker is 0xDA or 0xD9) break;
                if (marker is 0x01 or >= 0xD0 and <= 0xD7) continue;
                if (offset + 2 > bytes.Length) break;
                var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset,2));
                if (length < 2 || offset + length > bytes.Length) break;
                if (marker is >= 0xC0 and <= 0xC3 or >= 0xC5 and <= 0xC7 or >= 0xC9 and <= 0xCB or >= 0xCD and <= 0xCF)
                {
                    if (length < 8) break;
                    height = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset+3,2));
                    width = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset+5,2));
                    break;
                }
                offset += length;
            }
        }
        if (width <= 0 || height <= 0 || width > 12000 || height > 12000 || (long)width * height > 40000000)
            throw new ShopRegistrationException("请上传有效的 JPG 或 PNG 图片（边长最多 12000，最多 4000 万像素）。",400);
    }
}

public sealed partial class PlatformAdminRepository
{
    private static IEnumerable<(string Kind,ShopApplicationImage? Image)> Images(SubmitShopApplicationRequest request)
        => [("logo",request.Logo),("license",request.BusinessLicense),("storefront",request.Storefront)];

    private static async Task SaveApplicationImagesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, SubmitShopApplicationRequest request, CancellationToken ct)
    {
        foreach (var (kind,image) in Images(request))
        {
            if (image is null) continue;
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ShopApplicationImage(ApplicationId,Kind,FileName,Content,ContentHash)
                VALUES(@Id,@kind,@FileName,@Content,@hash);
                """,new {request.Id,kind,image.FileName,image.Content,hash=SHA256.HashData(image.Content)},transaction,cancellationToken:ct));
        }
    }

    private static async Task VerifyApplicationImagesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, SubmitShopApplicationRequest request, CancellationToken ct)
    {
        foreach (var (kind,image) in Images(request))
        {
            var saved = await connection.QuerySingleOrDefaultAsync<ImageDigest>(new CommandDefinition(
                "SELECT FileName,ContentHash FROM dbo.ShopApplicationImage WHERE ApplicationId=@Id AND Kind=@kind;",
                new {request.Id,kind},transaction,cancellationToken:ct));
            if ((image is null) != (saved is null) || image is not null && saved is not null
                && (image.FileName != saved.FileName || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(image.Content),saved.ContentHash)))
                throw new ShopRegistrationException("这次申请已提交，图片与原申请不同，请刷新查看原申请。",409);
        }
    }

    public async Task<ShopApplicationImage?> GetApplicationImageAsync(Guid id,string kind,string? subject,bool administrator,CancellationToken ct)
    {
        if (kind is not ("logo" or "license" or "storefront")) return null;
        await using var connection = new NpgsqlConnection(_connectionString);
        return await connection.QuerySingleOrDefaultAsync<ShopApplicationImage>(new CommandDefinition("""
            SELECT i.FileName,i.Content FROM dbo.ShopApplicationImage i
            JOIN dbo.ShopApplication a ON a.Id=i.ApplicationId
            WHERE i.ApplicationId=@id AND i.Kind=@kind AND (@administrator OR a.ApplicantSubject=@subject);
            """,new {id,kind,subject,administrator},cancellationToken:ct));
    }

    internal async Task<ShopApplicationImage?> GetDirectoryCoverAsync(int id, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        return await connection.QuerySingleOrDefaultAsync<ShopApplicationImage>(new CommandDefinition("""
            SELECT i.FileName,i.Content
            FROM dbo.Shop s
            JOIN dbo.Person p ON p.Id=s.OwnerId AND p.Active AND NOT p.Deleted
            JOIN dbo.ShopApplication a ON a.ShopId=s.Id AND a.Status=2 AND a.HostingMode='platform'
            JOIN dbo.ShopApplicationImage i ON i.ApplicationId=a.Id AND i.Kind='storefront'
            WHERE s.Id=@id AND NOT s.IsDisabled AND s.DatabaseProvisioningStatus=2
                AND s.CoverImageUrl='/platform-admin-api/api/shops/' || s.Id || '/cover'
            ORDER BY a.CreatedOnUtc DESC,a.Id DESC
            LIMIT 1
            """, new { id }, cancellationToken: ct));
    }

    private sealed class ImageDigest
    {
        public string FileName { get; set; } = "";
        public byte[] ContentHash { get; set; } = [];
    }
}

public static class ShopApplicationImageEndpoints
{
    public static void MapShopApplicationImages(this WebApplication app)
    {
        app.MapGet("/api/shop-applications/{id:guid}/images/{kind}", async (Guid id,string kind,HttpContext context,PlatformAdminRepository repository,CancellationToken ct) =>
        {
            var subject = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var administrator = context.User.HasClaim("scope","platform-admin")
                && Guid.TryParse(context.User.FindFirst("global_person_id")?.Value,out var person)
                && await repository.IsPlatformAdminAsync(person,ct);
            if (!administrator && !await ApplicationOwnership.HasApplicantAccessAsync(context))return Results.Forbid();
            if (!administrator && !await ApplicationOwnership.CheckAsync(context,repository,id,ct))return Results.NotFound();
            var image = await repository.GetApplicationImageAsync(id,kind,subject,administrator,ct);
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return image is null ? Results.NotFound() : Results.Ok(image);
        }).RequireAuthorization();
    }
}
