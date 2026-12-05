using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Mvc;

namespace eShop.WebApp.Services.Commerce;

internal static class WebTradeReminders
{
    internal static void MapWebTradeReminders(this WebApplication app)
    {
        app.MapGet("/trade-reminders/live", async (HttpContext http, WebStoreContext context, WebStoreClient store,
            [FromHeader(Name = "X-Trade-Account")] string? expectedAccount) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                if (context.Account().Subject != expectedAccount) return Results.Conflict();
                var feed = await store.TradeRemindersAsync();
                return Results.Ok(new
                {
                    feed.Available, feed.Partial,
                    keys = feed.Items.Select(row => $"{row.ShopId}:{row.EventKey:D}:{row.Kind}").ToArray()
                });
            }
            catch (WebWorkspaceException failure) { return Results.StatusCode((int)failure.Status); }
            catch (HttpRequestException) { return Results.StatusCode(503); }
            catch (TaskCanceledException) when (!http.RequestAborted.IsCancellationRequested) { return Results.StatusCode(503); }
        }).RequireAuthorization();
    }
}