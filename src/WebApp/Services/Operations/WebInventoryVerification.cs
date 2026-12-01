using System.Globalization;
using System.Net;
using System.Text.Json;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Operations;

public static class WebInventoryVerification
{
    public static string Purpose(string module, string view) => $"inventory-verify:{module}:{view}";

    public static void MapInventoryVerification(this WebApplication app)
    {
        app.MapPost("/operations/print/{module}/verify", async (string module, HttpContext http,
            IAntiforgery anti, WebOperationService service, WebStoreForms forms, WebStoreClient client) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                await anti.ValidateRequestAsync(http);
                if (!WebInventoryPrinting.Supports(module)) return Results.NotFound();
                var posted = await http.Request.ReadFormAsync();
                var code = posted["Code"].ToString();
                if (string.IsNullOrWhiteSpace(code) || code.Length > 256)
                    return Results.Problem("请提供256字以内的进销存识别码。", statusCode:400);
                var view = posted["View"].ToString();
                var scope = await service.Scope();
                var purpose = Purpose(module, view);
                var intent = forms.Read(posted["Token"], scope.Store, purpose);
                if (intent.Revision <= 0) return Results.BadRequest();
                // Only GETs are used downstream. A code cannot open another document or post a transaction.
                var page = await service.Read(module, view, intent.Revision.ToString(CultureInfo.InvariantCulture), QueryCollection.Empty);
                forms.Read(posted["Token"], page.Scope.Store, purpose);
                var document = await WebInventoryPrinting.Read(page, client);
                if (document.Id != intent.Revision || page.View.Key != view)
                    throw new WebWorkspaceException(HttpStatusCode.Conflict, "店铺或单据已变化，请重新打开扫码核对。");
                var label = document.MatchCode(code);
                var description = label is null ? $"{document.Title} {document.Number} · {document.Status}"
                    : $"{label.Name} · 商品 #{label.ProductId}" + (label.ReceiptLine is null ? ""
                        : $"\n批次 {label.BatchNo ?? "未填写"} · 生产 {label.ProductionDate:yyyy-MM-dd} · 到期 {label.ExpiryDate:yyyy-MM-dd}");
                return Results.Ok(new { document.ShopName, document.Number, Description = description, Code = code,
                    Notice = "仅识别核对，库存与账务未改变。" });
            }
            catch (AntiforgeryValidationException) { return Results.Problem("页面已过期，请刷新后重新核对。", statusCode:400); }
            catch (WebWorkspaceException e) { return Results.Problem(e.Message, statusCode:(int)e.Status); }
            catch (Exception e) when (e is FormatException or ArgumentException) { return Results.Problem(e.Message, statusCode:400); }
            catch (JsonException) { return Results.Problem("原单资料不完整，请返回单据重新查询。", statusCode:400); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            { return Results.Problem("暂时无法重新核验本店原单，请稍后重试。", statusCode:503); }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192),
            new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute { ValueLengthLimit = 4096 });
    }
}
