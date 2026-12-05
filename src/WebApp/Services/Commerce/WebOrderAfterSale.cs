using System.Net;
using System.Text.Json;
using eShop.StoreCommerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Commerce;

public static class WebOrderAfterSale
{
    public static string Url(int shop, Guid order, OrderAfterSaleRole role) =>
        $"/user/after-sales/{shop}/{order:D}/{OrderAfterSale.RolePath(role)}";

    internal static bool TryRole(string value, out OrderAfterSaleRole role) =>
        Enum.TryParse(value, true, out role) && OrderAfterSale.RolePath(role) == value && Enum.IsDefined(role);

    internal static void MapOrderAfterSale(this WebApplication app)
    {
        app.MapGet("/user/orders/find-repair/{desk}",(int shop,Guid order,string desk,IConfiguration config)=>
            config.GetValue<bool>("LocalCommerce:RepairOrderWitnessEnabled") && shop>0 && order!=Guid.Empty &&
            desk is "merchant" or "reviewer" ? Results.LocalRedirect(eShop.Chat.OrderWitnessRoutes.Repair(shop,order,desk))
                : Results.NotFound()).RequireAuthorization();
        app.MapGet("/user/after-sales/find/{role}", (int shop, Guid order, string role) =>
            TryRole(role, out var parsed) && parsed != OrderAfterSaleRole.Buyer && shop > 0 && order != Guid.Empty
                ? Results.Redirect(Url(shop, order, parsed)) : Results.BadRequest()).RequireAuthorization();

        app.MapPost("/user/after-sales/{shop:int}/{order:guid}/{role}/action", async (
            int shop, Guid order, string role, HttpContext http, IAntiforgery antiforgery, WebStoreClient store) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!TryRole(role, out var parsed)) return Results.NotFound();
            var page = Url(shop, order, parsed);
            try
            {
                await antiforgery.ValidateRequestAsync(http);
                var fields = await http.Request.ReadFormAsync(http.RequestAborted);
                if (!Enum.TryParse<OrderAfterSaleAction>(fields["action"], out var action) ||
                    !Enum.IsDefined(action) || !Guid.TryParse(fields["request"], out var request))
                    return Results.BadRequest();
                Guid[] Keys(string name) => fields[name].Select(x => Guid.TryParse(x, out var key) ? key : Guid.Empty).ToArray();
                Guid? Key(string name) => Guid.TryParse(fields[name], out var key) ? key : null;
                if (action is OrderAfterSaleAction.ReportMaintenanceFault or OrderAfterSaleAction.RespondMaintenanceFault or
                    OrderAfterSaleAction.ApproveMaintenanceRenewal or OrderAfterSaleAction.CheckoutMaintenanceRenewal)
                {
                    var section=(await store.ReadAfterSaleAsync(shop,order,parsed)).Maintenance;
                    if(section is null) return Results.NotFound();
                    var target=Key("target");
                    var kind=fields["kind"].ToString();
                    DateTimeOffset? visit=null;
                    if(action==OrderAfterSaleAction.RespondMaintenanceFault && kind=="Dispatch")
                        visit=OrderAfterSale.ParseMaintenanceVisit(fields["visit"]) ??
                            throw new InvalidOperationException("请选择北京时间的上门时段。");
                    if(action is OrderAfterSaleAction.ApproveMaintenanceRenewal or OrderAfterSaleAction.CheckoutMaintenanceRenewal &&
                        (section.Renewal is null || section.Renewal.QuoteKey!=target))
                        return Results.NotFound();
                    var maintenance=OrderAfterSale.MaintenanceCommand(shop,order,parsed,action,request,target,fields["text"],kind,
                        visit,section.Renewal?.Total);
                    var result=await store.WriteAfterSaleAsync(maintenance);
                    if(action==OrderAfterSaleAction.CheckoutMaintenanceRenewal &&
                        result.TryGetProperty("requestId",out var next) && next.TryGetGuid(out var nextOrder))
                        return Results.Redirect(WebStoreDisplay.OrderUrl(shop,nextOrder));
                    return Results.Redirect(page);
                }
                var category=action==OrderAfterSaleAction.Resolve && parsed==OrderAfterSaleRole.Reviewer
                    ? (await store.ReadAfterSaleAsync(shop,order,parsed)).Category : null;
                var command = OrderAfterSale.Command(shop, order, parsed, action, fields["text"], request, Key("photo"),
                    Keys("retain"), fields["checkedPhotos"] == "yes" ? Keys("checkedTransfer") : [], Key("refund"), category, Key("handoff"),
                    int.TryParse(fields["pieces"],out var pieces)?pieces:null,
                    decimal.TryParse(fields["expectedRefund"],System.Globalization.NumberStyles.AllowDecimalPoint,
                        System.Globalization.CultureInfo.InvariantCulture,out var amount)?amount:null);
                await store.WriteAfterSaleAsync(command);
                return Results.Redirect(page);
            }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            catch (WebWorkspaceException error) when (error.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
            { return Results.StatusCode((int)error.Status); }
            catch (WebWorkspaceException error) { return Results.Redirect($"{page}?notice={Uri.EscapeDataString(error.Message)}"); }
            catch (InvalidOperationException error) { return Results.Redirect($"{page}?notice={Uri.EscapeDataString(error.Message)}"); }
        }).RequireAuthorization();

        app.MapGet("/user/after-sales/{shop:int}/{order:guid}/{role}/photos/{transfer:guid}", async (
            int shop, Guid order, string role, Guid transfer, Guid? point, HttpContext http, WebStoreClient store) =>
        {
            if (!TryRole(role, out var parsed) || point.HasValue && parsed != OrderAfterSaleRole.Reviewer) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            try
            {
                var file = await store.ReadFulfillmentFileAsync(OrderAfterSale.PhotoPath(shop, order, transfer, parsed, point));
                return Results.File(file.Bytes, file.Mime);
            }
            catch (WebWorkspaceException error) { return Results.StatusCode((int)error.Status); }
        }).RequireAuthorization();
    }
}

public sealed partial class WebStoreClient
{
    internal Task<OrderAfterSaleView> ReadAfterSaleAsync(int shop, Guid order, OrderAfterSaleRole role) =>
        ReadAsync<OrderAfterSaleView>(OrderAfterSale.ViewPath(shop, order, role));

    internal Task<JsonElement> WriteAfterSaleAsync((string Path, System.Text.Json.Nodes.JsonObject Body) command) =>
        WriteAsync<JsonElement>(HttpMethod.Post, command.Path, command.Body);
}
