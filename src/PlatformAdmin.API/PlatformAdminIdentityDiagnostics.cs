namespace eShop.PlatformAdmin.API;

public static class PlatformAdminIdentityDiagnostics
{
    public static async Task CheckAsync(HttpContext context, RequestDelegate next)
    {
        // Authentication has already validated the token. This explains a denied request;
        // the endpoint's scope and live database authorization still run normally.
        if (context.Request.Path.StartsWithSegments("/api/platform")
            && context.User.Identity?.IsAuthenticated == true
            && context.User.IsInRole("PlatformAdministrators")
            && (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var personId) || personId == Guid.Empty))
        {
            await Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "管理员身份未关联",
                detail: "当前账号有平台管理员角色，但尚未关联有效的平台人员。请完成管理员人员关联；重新登录不能修复此配置问题。",
                extensions: new Dictionary<string, object?> { ["code"] = "platform_admin.person_binding_missing" })
                .ExecuteAsync(context);
            return;
        }
        await next(context);
    }
}
