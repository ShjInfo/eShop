using System.Globalization;
using System.Text.Json;
using eShop.Festivals;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Operations;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Maintenance;
public static class FestivalWebEndpoints
{
    public static void MapFestivalEditor(this WebApplication app)
    {
        app.MapGet("/festival/style.css", () => Results.Text(FestivalPresentation.Css + """
            .festival-admin-layout{display:grid;grid-template-columns:190px minmax(240px,1fr) 330px;gap:20px}.festival-admin-layout nav{display:grid;align-content:start;gap:9px;max-height:75vh;overflow:auto}.festival-admin-layout form{display:grid;gap:12px}.festival-admin-layout label{display:grid;gap:5px}.festival-admin-layout input,.festival-admin-layout textarea,.festival-admin-layout select{max-width:100%;padding:9px;font:inherit}.festival-editor-preview{position:sticky;top:90px;align-self:start}.festival-editor-preview .festival-float{position:relative;inset:auto;margin-top:10px}.festival-editor-preview h2{font-size:16px}@media(max-width:1000px){.festival-admin-layout{grid-template-columns:160px 1fr}.festival-editor-preview{grid-column:1/-1;position:static}}@media(max-width:600px){.festival-admin-layout{grid-template-columns:1fr}.festival-admin-layout nav{max-height:160px}}
            [data-festival-platform]{position:relative}[data-festival-platform]::after{content:attr(data-festival-glyph);position:absolute;right:-6px;top:0;font-size:16px;filter:drop-shadow(0 1px 2px #fff)}.festival-street-theme::after{content:attr(data-festival-decor);position:absolute;right:6%;top:8px;font-size:36px;opacity:.72;pointer-events:none;letter-spacing:15px}.festival-street-theme.theme-winter-blue::after{color:#d7f3ff}.festival-street-theme.theme-festive-red::after{color:#c84738}
            """, "text/css; charset=utf-8"));
        app.MapPost("/maintenance/festivals/save", async (HttpContext http, IAntiforgery anti, WebMaintenanceService maintenance, WebStoreClient client) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                await anti.ValidateRequestAsync(http); await maintenance.Scope("festival-calendar");
                var f = await http.Request.ReadFormAsync(); string Value(string key) => f[key].ToString();
                if (!Guid.TryParse(Value("Id"), out var id) || !long.TryParse(Value("Revision"), out var revision) ||
                    !DateOnly.TryParseExact(Value("Date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || !int.TryParse(Value("LeadDays"), out var lead)) return Results.BadRequest("日期或版本无效。");
                var draft = new PlatformFestival(id, Value("Name"), date, Value("Category"), Value("LunarText"), Value("Description"),
                    Value("Enabled") == "true", lead, Value("Theme"), Value("Icon"), Value("Headline"), Value("Invitation"), Value("SearchTerm"), Value("Animation"), Value("Typography"), Value("ChangePlatformMark") == "true", Value("ChangeStreetScene") == "true");
                PlatformFestivalRules.Validate(draft);
                await client.MaintenanceAsync($"api/platform/festivals/{id}", HttpMethod.Put, JsonSerializer.SerializeToNode(new SavePlatformFestival(revision, draft, Value("Publish") == "true"), WebOperationFields.Json));
                return Results.LocalRedirect($"/maintenance/festivals?id={id}");
            }
            catch (AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请重新打开节日日历。"); }
            catch (WebWorkspaceException e) { return Results.Problem(e.Message, statusCode: (int)e.Status); }
            catch (ArgumentException e) { return Results.BadRequest(e.Message); }
        }).RequireAuthorization();
    }
}
