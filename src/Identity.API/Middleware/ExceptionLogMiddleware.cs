using System.Security.Claims;
using eShop.Identity.API.Data;
using eShop.Identity.API.Models;
namespace eShop.Identity.API.Middleware;
public sealed class ExceptionLogMiddleware(RequestDelegate next, ILogger<ExceptionLogMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try { await next(context); }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled {Method} {Path}",context.Request.Method,context.Request.Path);
            throw;
        }
    }
}
