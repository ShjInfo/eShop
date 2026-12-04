using System.Net;
using System.Text.Json;
using eShop.StoreCommerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace eShop.WebApp.Services.Commerce;

public static class WebServiceFulfillment
{
    public static string Url(int shop, Guid order, bool worker = false) =>
        $"/user/service-orders/{shop}/{order:D}/{(worker ? "worker" : "customer")}";

    internal static void MapServiceFulfillment(this WebApplication app)
    {
        app.MapOrderAfterSale();
        app.MapGet("/operations/service-fulfillment", async (int shop, Guid order, WebStoreClient store) =>
        {
            try
            {
                await store.ServiceFulfillmentAsync(shop, order, true);
                return Results.Redirect(Url(shop, order, true));
            }
            catch (WebWorkspaceException error) { return Results.StatusCode((int)error.Status); }
        }).RequireAuthorization();
        app.MapGet("/user/service-orders/{shop:int}/{order:guid}/visits/{line:guid}/access", async (
            int shop, Guid order, Guid line, HttpContext http, WebStoreClient store) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            try { return Results.Json(await store.ServiceVisitAccessAsync(shop, order, line)); }
            catch (WebWorkspaceException error) { return Results.StatusCode((int)error.Status); }
        }).RequireAuthorization();
        app.MapPost("/user/service-orders/{shop:int}/{order:guid}/{role}/action", async (
            int shop, Guid order, string role, HttpContext http, IAntiforgery antiforgery, WebStoreClient store) =>
        {
            if (role is not ("worker" or "customer")) return Results.NotFound();
            var worker = role == "worker";
            var page = Url(shop, order, worker);
            try
            {
                await antiforgery.ValidateRequestAsync(http);
                var form = await http.Request.ReadFormAsync(http.RequestAborted);
                if (!Enum.TryParse<FulfillmentAction>(form["action"], out var action) || !Guid.TryParse(form["request"], out var request)
                    || request == Guid.Empty) return Results.BadRequest();
                var current = await store.ServiceFulfillmentAsync(shop, order, worker);
                Guid? line = Guid.TryParse(form["line"], out var lineKey) ? lineKey : null;
                var file = form.Files.GetFile("file");
                byte[]? bytes = null;
                if (file is not null)
                {
                    var limit = ServiceFulfillment.FileLimit(action);
                    if (file.Length <= 0 || file.Length > limit) throw new InvalidOperationException("文件大小超出本单允许范围。");
                    using var buffer = new MemoryStream((int)file.Length);
                    await file.CopyToAsync(buffer, http.RequestAborted);
                    bytes = buffer.ToArray();
                }
                var values = form.Where(pair => pair.Key.StartsWith("value-", StringComparison.Ordinal))
                    .ToDictionary(pair => pair.Key[6..], pair => pair.Value.ToString());
                await store.ApplyServiceFulfillmentAsync(shop, current, worker, action, line, request, form["note"], bytes,
                    file?.FileName, form["authorized"] == "yes", values);
                return Results.Redirect(page);
            }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            catch (WebWorkspaceException error) when (error.Status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            { return Results.StatusCode((int)error.Status); }
            catch (WebWorkspaceException error) { return Message(page, error.Message); }
            catch (InvalidOperationException error) { return Message(page, error.Message); }
        }).RequireAuthorization().WithMetadata(new RequestSizeLimitAttribute(ServiceFulfillment.PhotoLimit + 1024 * 64));
        app.MapPost("/user/boarding-pickup/{shop:int}/{order:guid}/{transfer:guid}/confirm", async (
            int shop, Guid order, Guid transfer, HttpContext http, IAntiforgery antiforgery, WebStoreClient store) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            try
            {
                await antiforgery.ValidateRequestAsync(http);
                await store.ConfirmBoardingPickupAsync(shop, order, transfer);
                return Results.Redirect($"/user/boarding-pickup/{shop}/{order:D}/{transfer:D}");
            }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            catch (WebWorkspaceException error) { return Results.StatusCode((int)error.Status); }
        }).RequireAuthorization();

        app.MapGet("/user/service-orders/{shop:int}/{order:guid}/boarding-photos/{transfer:guid}", (
            int shop, Guid order, Guid transfer, HttpContext http, WebStoreClient store) =>
            BoardingPhotoAsync(shop, order, transfer, http, store, false)).RequireAuthorization();
        app.MapGet("/user/boarding-pickup/{shop:int}/{order:guid}/{transfer:guid}/photo", (
            int shop, Guid order, Guid transfer, HttpContext http, WebStoreClient store) =>
            BoardingPhotoAsync(shop, order, transfer, http, store, true)).RequireAuthorization();

        app.MapGet("/user/service-orders/{shop:int}/{order:guid}/{role}/files/{key:guid}", async (
            int shop, Guid order, string role, Guid key, Guid? line, HttpContext http, WebStoreClient store) =>
        {
            if (role is not ("worker" or "customer")) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            try
            {
                var file = await store.ServiceFulfillmentFileAsync(shop, order, role == "worker", key, line);
                return Results.File(file.Bytes, file.Mime, file.Name);
            }
            catch (WebWorkspaceException error) { return Results.StatusCode((int)error.Status); }
        }).RequireAuthorization();
    }

    private static IResult Message(string page, string text) =>
        Results.Redirect($"{page}?notice={Uri.EscapeDataString(text[..Math.Min(text.Length, 220)])}");

    private static async Task<IResult> BoardingPhotoAsync(int shop, Guid order, Guid transfer, HttpContext http, WebStoreClient store, bool pickup)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        try
        {
            var file = await store.ReadFulfillmentFileAsync(ServiceFulfillment.BoardingPhotoPath(shop, order, transfer, pickup));
            return Results.File(file.Bytes, file.Mime);
        }
        catch (WebWorkspaceException error) { return Results.StatusCode((int)error.Status); }
    }
}

public sealed partial class WebStoreClient
{
    internal Task<ServiceFulfillmentOrder> ServiceFulfillmentAsync(int shop, Guid order, bool worker) =>
        ReadAsync<ServiceFulfillmentOrder>(ServiceFulfillment.ViewPath(shop, order, worker));

    internal Task<ServiceVisitAccess> ServiceVisitAccessAsync(int shop, Guid order, Guid line) =>
        ReadAsync<ServiceVisitAccess>(ServiceFulfillment.VisitAccessPath(shop, order, line));

    internal Task<ServiceBoardingPickup> BoardingPickupAsync(int shop, Guid order, Guid transfer) =>
        ReadAsync<ServiceBoardingPickup>(ServiceFulfillment.BoardingPickupPath(shop, order, transfer));

    internal Task<ServiceBoardingPickup> ConfirmBoardingPickupAsync(int shop, Guid order, Guid transfer) =>
        WriteAsync<ServiceBoardingPickup>(HttpMethod.Post, ServiceFulfillment.BoardingPickupPath(shop, order, transfer), new { });

    internal Task<JsonElement> ApplyServiceFulfillmentAsync(int shop, ServiceFulfillmentOrder order, bool worker,
        FulfillmentAction action, Guid? line, Guid request, string? note, byte[]? bytes, string? filename, bool authorized,
        IReadOnlyDictionary<string, string> values)
    {
        var command = ServiceFulfillment.Command(shop, order, worker, action, line, request, note, bytes, filename, authorized, values);
        return WriteAsync<JsonElement>(ServiceFulfillment.Method(action), command.Path, command.Payload);
    }

    internal async Task<(byte[] Bytes, string Mime, string Name)> ServiceFulfillmentFileAsync(int shop, Guid order,
        bool worker, Guid key, Guid? line)
    {
        await ServiceFulfillmentAsync(shop, order, worker);
        return await ReadFulfillmentFileAsync(ServiceFulfillment.FilePath(shop, order, worker, key, line));
    }

    internal async Task<(byte[] Bytes, string Mime, string Name)> ReadFulfillmentFileAsync(string path)
    {
        using var request = await RequestAsync(HttpMethod.Get, path);
        var ct = accessor.HttpContext!.RequestAborted;
        using var result = await clients.CreateClient("WebCommerce").SendAsync(request, ct);
        if (!result.IsSuccessStatusCode) throw await ErrorAsync(result, ct);
        return (await result.Content.ReadAsByteArrayAsync(ct), result.Content.Headers.ContentType?.MediaType ?? "application/octet-stream",
            result.Content.Headers.ContentDisposition?.FileNameStar ?? result.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "履约凭据");
    }
}
