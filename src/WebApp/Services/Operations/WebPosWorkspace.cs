using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Operations;

public sealed record WebPosWorkspaceData(WebOperationScope Scope, JsonArray Terminals, long TerminalId,
    JsonNode? Shift, JsonArray Products, string ContextToken, string? SaleToken, string? SendToken);

public static class WebPosWorkspace
{
    public static async Task<WebPosWorkspaceData> Load(WebOperationPage page, WebOperationService service,
        WebStoreClient client, WebStoreForms forms)
    {
        var terminals = await client.OperationAsync(page.Scope.Store.ShopId, "api/shop/pos/terminals") as JsonArray ?? [];
        var selected = page.Id is null ? terminals.FirstOrDefault() : terminals.FirstOrDefault(t => t?["id"]?.ToString() == page.Id);
        if (page.Id is not null && selected is null) throw new WebWorkspaceException(HttpStatusCode.NotFound, "本店收银台不存在，请重新选择。");
        var terminal = selected?["id"]?.GetValue<long>() ?? 0;
        JsonNode? shift = null;
        string? sale = null, send = null;
        if (terminal > 0)
        {
            var session = await service.Read("pos", "session", terminal.ToString(CultureInfo.InvariantCulture), QueryCollection.Empty);
            shift = session.Data?["shift"]?.DeepClone();
            if (shift is not null && WebOperationService.CanWrite(page.Scope, page.Module.Actions.Single(a => a.Key == "sale"), "session"))
            {
                sale = await service.FormTokenAsync(session, page.Module.Actions.Single(a => a.Key == "sale"));
                send = await service.FormTokenAsync(session, page.Module.Actions.Single(a => a.Key == "send"));
            }
        }
        var products = terminal > 0 ? await Products(client, page.Scope, terminal, "*") : [];
        return new(page.Scope, terminals, terminal, shift, products,
            forms.Protect(page.Scope.Store, "pos-workspace", revision: terminal), sale, send);
    }

    private static async Task<JsonArray> Products(WebStoreClient client, WebOperationScope scope, long terminal, string query) =>
        await client.OperationAsync(scope.Store.ShopId, $"api/shop/pos/products?query={Uri.EscapeDataString(query)}&terminalId={terminal}") as JsonArray ?? [];

    public static void MapPosWorkspace(this WebApplication app)
    {
        app.MapPost("/operations/pos/products", async (HttpContext http, IAntiforgery anti, WebOperationService service, WebStoreClient client, WebStoreForms forms) =>
            await Run(http, anti, async form =>
            {
                var scope = await service.Scope();
                if (scope.Role is not ("Owner" or "Cashier")) return Results.Forbid();
                var context = forms.Read(form["ContextToken"], scope.Store, "pos-workspace");
                if (context.Revision <= 0) return Results.BadRequest();
                var query = form["Query"].ToString().Trim();
                if (query.Length is < 1 or > 128) throw new FormatException("请输入128字以内的商品名称、货号或条码。");
                return Results.Ok(await Products(client, scope, context.Revision, query));
            })).RequireAuthorization();

        app.MapPost("/operations/pos/quote", async (HttpContext http, IAntiforgery anti, WebOperationService service) =>
            await Run(http, anti, async form =>
            {
                var token = form["Token"].ToString();
                var (_, _, action) = await service.Validate(token, "pos", "edit");
                EnsureAction(action.Key);
                // The ordinary business form pipeline seals shift, cashier, sale key and authoritative quote.
                var reviewed = await service.Review(token, "pos", form);
                var intent = service.Inspect(reviewed);
                if (action.Key == "sale")
                {
                    var tender = JsonNode.Parse(intent.Body)?["tender"];
                    if (tender?["provider"]?.ToString() != "Manual" || tender?["method"]?.ToString() is not ("Cash" or "BankCard" or "AggregateQr"))
                        throw new FormatException("网页收银请使用实际到账的现金、银行卡或手工扫码方式。");
                }
                return Results.Ok(new { token = reviewed, action = action.Key, quote = JsonNode.Parse(intent.Quote ?? "null"), shopName = (await service.Scope()).Store.ShopName });
            })).RequireAuthorization();

        app.MapPost("/operations/pos/payment-options", async (HttpContext http, IAntiforgery anti, WebOperationService service, WebStoreClient client, WebStoreForms forms) =>
            await Run(http, anti, async form =>
            {
                var scope = await service.Scope();
                if (scope.Role is not ("Owner" or "Cashier")) return Results.Forbid();
                forms.Read(form["ContextToken"], scope.Store, "pos-workspace");
                var accounts = await client.OperationAsync(scope.Store.ShopId, "api/shop/funds/accounts");
                var qrs = await client.OperationAsync(scope.Store.ShopId, "api/shop/pos/payment-qrs?usable=true");
                return Results.Ok(new { accounts, qrs });
            })).RequireAuthorization();

        app.MapPost("/operations/pos/scan-check", async (HttpContext http, IAntiforgery anti, WebOperationService service, WebStoreClient client, WebStoreForms forms) =>
            await Run(http, anti, async form =>
            {
                var scope = await service.Scope();
                if (!WebOperationService.CanWrite(scope, WebOperationCatalog.Module("pos").Actions.Single(a => a.Key == "sale"), "session")) return Results.Forbid();
                forms.Read(form["ContextToken"], scope.Store, "pos-workspace");
                if (!Guid.TryParse(form["ScanId"], out var scan) || scan == Guid.Empty ||
                    !long.TryParse(form["ProductId"], out var product) || product <= 0 ||
                    !decimal.TryParse(form["Elapsed"], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var elapsed) || elapsed is < 0 or > 60)
                    throw new FormatException("扫码记录无效，请重新查询商品。");
                return Results.Ok(await client.OperationAsync(scope.Store.ShopId, "api/shop/pos/loss/scans", HttpMethod.Post,
                    JsonSerializer.SerializeToNode(new { scanId = scan, productId = product, elapsedSeconds = elapsed, offline = false }), scan.ToString("N")));
            })).RequireAuthorization();

        app.MapPost("/operations/pos/restore", async (HttpContext http, IAntiforgery anti, WebOperationService service) =>
            await Run(http, anti, async form =>
            {
                var (intent, scope, action) = await service.Validate(form["Token"].ToString(), "pos", "review");
                EnsureAction(action.Key);
                return Results.Ok(new { token = form["Token"].ToString(), action = action.Key, quote = JsonNode.Parse(intent.Quote ?? "null"), shopName = scope.Store.ShopName });
            })).RequireAuthorization();

        app.MapPost("/operations/pos/execute", async (HttpContext http, IAntiforgery anti, WebOperationService service, WebOperationReceipts receipts) =>
            await Run(http, anti, async form =>
            {
                if (form["Confirmed"] != "true") throw new FormatException("请先核对本单及实际到账情况。");
                var token = form["Token"].ToString();
                var (_, _, action) = await service.Validate(token, "pos", "review");
                EnsureAction(action.Key);
                var intent = service.Inspect(token);
                if (action.Key == "sale" && JsonNode.Parse(intent.Body)?["tender"]?["provider"]?.ToString() != "Manual")
                    throw new FormatException("网页工作区仅办理已核实到账的实际收款。");
                try
                {
                    var result = await service.Execute(token, "pos");
                    return Results.Ok(new { action = action.Key, result });
                }
                catch (WebWorkspaceException e) when ((int)e.Status < 500)
                {
                    // A durable rejection of this exact body proves it was not posted. Unknown/sending
                    // outcomes must retain their original key, including errors from stale identity.
                    if (await receipts.State(intent) != "Rejected") throw;
                    var session = await service.Read("pos", "session", intent.Id, QueryCollection.Empty);
                    var replacement = await service.FormTokenAsync(session, action);
                    return Results.Json(new { detail = e.Message, outcome = "rejected", editToken = replacement, action = action.Key }, statusCode: (int)e.Status);
                }
            })).RequireAuthorization();
    }

    private static void EnsureAction(string action)
    {
        if (action is not ("sale" or "send")) throw new WebWorkspaceException(HttpStatusCode.BadRequest, "此操作不能在收银工作区办理。");
    }

    private static async Task<IResult> Run(HttpContext http, IAntiforgery anti, Func<IFormCollection, Task<IResult>> action)
    {
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            await anti.ValidateRequestAsync(http);
            return await action(await http.Request.ReadFormAsync());
        }
        catch (AntiforgeryValidationException) { return Results.Problem("页面已过期，请重新打开收银页。", statusCode: 400); }
        catch (WebWorkspaceException e) { return Results.Problem(e.Message, statusCode: (int)e.Status); }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException) { return Results.Problem(e.Message, statusCode: 400); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        { return Results.Problem("暂未确认处理结果；若已点击确认，请保留原请求核对或重试，避免另开一单。", statusCode: 503); }
    }
}
