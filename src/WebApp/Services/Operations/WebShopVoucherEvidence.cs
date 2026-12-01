using System.Text.Json;
using eShop.Shop.API;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Operations;

internal static class WebShopVoucherEvidence
{
    internal static void MapShopVoucherEvidence(this WebApplication app)
    {
        app.MapPost("/operations/work/vouchers/recognize", RecognizeAsync).RequireAuthorization()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(3 * 1024 * 1024));
    }

    private static async Task<IResult> RecognizeAsync(HttpContext http, IAntiforgery antiforgery,
        WebOperationService service, WebStoreClient client)
    {
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var (_, scope, action) = await service.Validate(form["Token"].ToString(), "vouchers", "edit");
            if (action.Key != "create") return Results.Forbid();
            var image = await ReadFileAsync(Guid.NewGuid(), form.Files.GetFile("Image"), http.RequestAborted);
            if (image.ContentType == "application/pdf") return Results.Problem("请选择 PNG 或 JPEG 图片。", statusCode: 400);
            var result = await client.OperationAsync(scope.Store.ShopId, $"@api/shop-vouchers/{scope.Store.ShopId}/recognize",
                HttpMethod.Post, JsonSerializer.SerializeToNode(new { Name = image.FileName, Content = image.Data }));
            return Results.Json(result);
        }
        catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请刷新后重试。"); }
        catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
        catch (FormatException error) { return Results.Problem(error.Message, statusCode: 400); }
    }

    internal static async Task<ShopVoucherDocumentUpload[]> ReadDocumentsAsync(IFormCollection form, int lineCount, CancellationToken ct)
    {
        if (form["EvidenceUpload"].Count > 5) throw new FormatException("每张凭证最多附 5 份原单资料。");
        var keys = new HashSet<Guid>();
        var documents = new List<ShopVoucherDocumentUpload>();
        foreach (var entry in form["EvidenceUpload"])
        {
            var parts = entry?.Split(':');
            if (parts is not { Length: 2 } || !Guid.TryParse(parts[0], out var key) || key == Guid.Empty ||
                !keys.Add(key))
                throw new FormatException("原单资料编号或归属无效。");
            int? lineNo = null;
            if (parts[1] != Guid.Empty.ToString("D"))
            {
                if (!int.TryParse(parts[1], out var line) || line < 1 || line > lineCount)
                    throw new FormatException("附件所属分录不存在。");
                lineNo = line;
            }
            var document = await ReadFileAsync(key, form.Files.GetFile($"EvidenceUpload-{key:D}"), ct);
            documents.Add(document with { LineNo = lineNo });
        }
        return documents.ToArray();
    }

    private static async Task<ShopVoucherDocumentUpload> ReadFileAsync(Guid key, IFormFile? file, CancellationToken ct)
    {
        if (file is not { Length: > 0 and <= 2097152 }) throw new FormatException("每份原单资料不得超过 2 MB。");
        var name = Path.GetFileName(file.FileName);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(char.IsControl) || name.IndexOfAny(['/', '\\']) >= 0)
            throw new FormatException("原单资料文件名无效。");
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        var data = buffer.ToArray();
        var mime = data.AsSpan().StartsWith(new byte[] { 137,80,78,71,13,10,26,10 }) ? "image/png"
            : data.AsSpan().StartsWith(new byte[] { 255,216,255 }) ? "image/jpeg"
            : data.AsSpan().StartsWith("%PDF-"u8) ? "application/pdf" : null;
        if (mime is null) throw new FormatException("原单资料仅支持 PNG、JPEG 和 PDF。");
        return new(key, name, mime, data);
    }
}
