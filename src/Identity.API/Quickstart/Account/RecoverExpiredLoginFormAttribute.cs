using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Core.Infrastructure;
using Microsoft.AspNetCore.Mvc.Filters;

namespace IdentityServerHost.Quickstart.UI;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class RecoverExpiredLoginFormAttribute : Attribute, IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is not IAntiforgeryValidationFailedResult)
        {
            return;
        }

        // Start with a fresh form. Never replay a rejected submission or retain the password.
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        context.Result = new RedirectToActionResult("Login", "Account", new
        {
            returnUrl = context.HttpContext.Request.Query["ReturnUrl"].ToString(),
            expiredForm = true
        });
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}
