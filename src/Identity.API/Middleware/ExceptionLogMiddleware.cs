using System.Security.Claims;
using eShop.Identity.API.Data;
using eShop.Identity.API.Models;
namespace eShop.Identity.API.Middleware;
public sealed class ExceptionLogMiddleware(RequestDelegate next, ILogger<ExceptionLogMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, ApplicationDbContext db)
    {
        try { await next(context); }
        catch (Exception ex)
        {
            var personId = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            db.ClientLogs.Add(new ClientLog { LogLevelId = 50, ShortMessage = $"Unhandled {context.Request.Method} {context.Request.Path}", FullMessage = $"Request: {context.Request.Method} {context.Request.Path}{context.Request.QueryString}\nTraceId: {context.TraceIdentifier}\n{ex}", PersonId = personId ?? "", CreatedOnUtc = DateTime.UtcNow });
            try { await db.SaveChangesAsync(); } catch (Exception logError) { logger.LogError(logError, "Unable to persist backend exception log"); }
            logger.LogError(ex, "Unhandled backend exception");
            throw;
        }
    }
}
