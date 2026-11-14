using System.Security.Claims;
using System.Security.Cryptography;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public static class ShopAgreementSigningValidation
{
    public static void Validate(ShopAgreementSigning? signing,string? version)
    {
        if (signing is null) return;
        if (!signing.Confirmed || string.IsNullOrWhiteSpace(signing.SignerName) || signing.SignerName.Trim().Length > 200)
            throw new ShopRegistrationException("请填写签署人姓名，并确认已阅读本版本协议。",400);
        if (string.IsNullOrWhiteSpace(version)) throw new ShopRegistrationException("请先加载需要签署的协议版本。",400);
        if (signing.SignaturePng is null && signing.SignedFile is null) throw new ShopRegistrationException("请手写签名或上传已签署协议。",400);
        if (signing.SignaturePng is { } signature)
        {
            if (signature.Length > 524288) throw new ShopRegistrationException("签名图片不能超过 512 KB。",400);
            ShopApplicationImageValidation.Validate(new("signature.png",signature));
        }
        if (signing.SignedFile is { } file) ValidateSignedFile(file);
    }
    public static void ValidateSignedFile(ShopApplicationFile file)
    {
        if (string.IsNullOrWhiteSpace(file.FileName) || file.FileName.Length > 200 || file.FileName.Any(char.IsControl) || file.FileName.IndexOfAny(['/', '\\']) >= 0)
            throw new ShopRegistrationException("已签协议文件名无效。",400);
        if (file.Content is not { Length: > 0 and <= 5242880 }) throw new ShopRegistrationException("已签协议文件不能超过 5 MB。",400);
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension == ".pdf" && file.ContentType == "application/pdf" && file.Content.Length >= 5 && file.Content.AsSpan(0,5).SequenceEqual("%PDF-"u8)) return;
        if ((extension == ".png" && file.ContentType == "image/png") || (extension is ".jpg" or ".jpeg" && file.ContentType == "image/jpeg"))
        { ShopApplicationImageValidation.Validate(new(file.FileName,file.Content)); return; }
        throw new ShopRegistrationException("已签协议仅支持 PDF、JPG、PNG，文件内容须与格式一致。",400);
    }
}

public sealed partial class PlatformAdminRepository
{
    private async Task SaveAgreementSigningAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,string subject,SubmitShopApplicationRequest request,CancellationToken ct)
    {
        if (request.AgreementSigning is not { } signing) return;
        ShopApplicationFile agreement;
        if (request.AgreementVersion == "template-v1")
            agreement = new("shop-agreement-template.txt",await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory,"AgreementTemplate.txt"),ct),"text/plain; charset=utf-8");
        else
        {
            var source = await GetAgreementAsync(Guid.Parse(request.AgreementVersion!),ct)
                ?? throw new ShopRegistrationException("协议版本不存在，请刷新后重试。",400);
            agreement = new(source.FileName,source.Content,"application/pdf");
        }
        var file = signing.SignedFile;
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopApplicationAgreementSigning(ApplicationId,AgreementVersion,SignerSubject,SignerName,
                AgreementSnapshot,AgreementFileName,AgreementContentType,AgreementHash,SignaturePng,SignatureHash,
                SignedFile,SignedFileName,SignedFileContentType,SignedFileHash)
            VALUES(@Id,@AgreementVersion,@subject,@name,@snapshot,@sourceName,@sourceType,@sourceHash,@SignaturePng,@signatureHash,
                @fileContent,@fileName,@fileType,@fileHash);
            """,new {request.Id,request.AgreementVersion,subject,name=signing.SignerName.Trim(),snapshot=agreement.Content,
                sourceName=agreement.FileName,sourceType=agreement.ContentType,sourceHash=SHA256.HashData(agreement.Content),signing.SignaturePng,
                signatureHash=Hash(signing.SignaturePng),fileContent=file?.Content,fileName=file?.FileName,fileType=file?.ContentType,fileHash=Hash(file?.Content)},transaction,cancellationToken:ct));
    }

    private static byte[]? Hash(byte[]? content) => content is null ? null : SHA256.HashData(content);
    private static bool SameHash(byte[]? first,byte[]? second) => first is null ? second is null : second is not null && CryptographicOperations.FixedTimeEquals(first,second);
    private static async Task VerifyAgreementSigningAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,SubmitShopApplicationRequest request,CancellationToken ct)
    {
        var saved = await connection.QuerySingleOrDefaultAsync<SigningDigest>(new CommandDefinition(
            "SELECT SignerName,SignatureHash,SignedFileName,SignedFileContentType,SignedFileHash FROM dbo.ShopApplicationAgreementSigning WHERE ApplicationId=@Id;",new {request.Id},transaction,cancellationToken:ct));
        var signing = request.AgreementSigning;
        if ((saved is null) != (signing is null) || saved is not null && signing is not null
            && (saved.SignerName != signing.SignerName.Trim() || !SameHash(saved.SignatureHash,Hash(signing.SignaturePng))
                || saved.SignedFileName != signing.SignedFile?.FileName || saved.SignedFileContentType != signing.SignedFile?.ContentType
                || !SameHash(saved.SignedFileHash,Hash(signing.SignedFile?.Content))))
            throw new ShopRegistrationException("该申请已提交，签署资料与原申请不同，请刷新查看归档记录。",409);
    }

    public async Task<ShopApplicationFile?> GetAgreementArchiveAsync(Guid id,string kind,string? subject,bool administrator,CancellationToken ct)
    {
        var columns = kind switch
        {
            "signature" => "'signature.png' AS FileName,g.SignaturePng AS Content,'image/png' AS ContentType",
            "signed" => "g.SignedFileName AS FileName,g.SignedFile AS Content,g.SignedFileContentType AS ContentType",
            "source" => "g.AgreementFileName AS FileName,g.AgreementSnapshot AS Content,g.AgreementContentType AS ContentType",
            _ => null
        };
        if (columns is null) return null;
        var required = kind == "signature" ? "g.SignaturePng" : kind == "signed" ? "g.SignedFile" : "g.AgreementSnapshot";
        await using var connection = new NpgsqlConnection(_connectionString);
        return await connection.QuerySingleOrDefaultAsync<ShopApplicationFile>(new CommandDefinition(
            $"SELECT {columns} FROM dbo.ShopApplicationAgreementSigning g JOIN dbo.ShopApplication a ON a.Id=g.ApplicationId WHERE g.ApplicationId=@id AND (@administrator OR a.ApplicantSubject=@subject) AND {required} IS NOT NULL;",new {id,subject,administrator},cancellationToken:ct));
    }
    private sealed class SigningDigest
    {
        public string SignerName { get; set; } = "";
        public byte[]? SignatureHash { get; set; }
        public string? SignedFileName { get; set; }
        public string? SignedFileContentType { get; set; }
        public byte[]? SignedFileHash { get; set; }
    }
}

public static class ShopAgreementSigningEndpoints
{
    public static void MapShopAgreementSigning(this WebApplication app)
    {
        app.MapGet("/api/shop-applications/{id:guid}/agreement-archive/{kind}",async (Guid id,string kind,HttpContext context,PlatformAdminRepository repository,CancellationToken ct) =>
        {
            var administrator = context.User.HasClaim("scope","platform-admin") && Guid.TryParse(context.User.FindFirst("global_person_id")?.Value,out var person) && await repository.IsPlatformAdminAsync(person,ct);
            if (!administrator && !await ApplicationOwnership.HasApplicantAccessAsync(context))return Results.Forbid();
            if (!administrator && !await ApplicationOwnership.CheckAsync(context,repository,id,ct))return Results.NotFound();
            var subject = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var file = await repository.GetAgreementArchiveAsync(id,kind,subject,administrator,ct);
            context.Response.Headers.CacheControl="no-store";
            context.Response.Headers.XContentTypeOptions="nosniff";
            return file is null ? Results.NotFound() : Results.Ok(file);
        }).RequireAuthorization();
    }
}
