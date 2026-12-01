using System.Security.Claims;
using eShop.PlatformBilling;
using eShop.Shop.API;

namespace eShop.PlatformAdmin.API;

internal static class ShopVoucherEvidenceRecognition
{
    internal static void MapShopVoucherEvidenceRecognition(this WebApplication app)
    {
        app.MapPost("/api/shop-vouchers/{shopId:int}/recognize", RecognizeAsync).RequireAuthorization()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(3 * 1024 * 1024));
    }

    private static async Task<IResult> RecognizeAsync(int shopId, PlatformJournalAttachment file, HttpContext http,
        HostedShopRuntime runtime, ChatImageReader reader, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(http.User.FindFirstValue("global_person_id"), out var actor) || actor == Guid.Empty)
            return Results.Forbid();
        if (file.Content is not { Length: > 0 and <= 2097152 })
            return Results.Problem("请选择 2 MB 以内的 PNG 或 JPEG 图片。", statusCode: 400);
        try
        {
            var shop = await runtime.OpenAsync(shopId, ct);
            await using var db = await new ShopOperationsRepository(shop.ConnectionString).OpenAsync(ct);
            if (await ShopStaffAuthorization.GetRoleAsync(db, actor, ct) is not ("Owner" or "Accountant"))
                return Results.Forbid();
            var text = await reader.ReadTextAsync(file.Content, Tesseract.PageSegMode.Auto, ct, improveReceiptContrast: true);
            return Results.Ok(new { text });
        }
        catch (ShopRegistrationException error) { return Results.Problem(error.Message, statusCode: error.StatusCode); }
        catch (ShopOperationException error) { return Results.Problem(error.Message, statusCode: error.StatusCode); }
    }
}
