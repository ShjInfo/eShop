using System.Net.Http.Headers;
using System.Security.Claims;

namespace eShop.PlatformAdmin.API;

public static class ShopApplicationEndpoints
{
    public static void MapShopApplications(this WebApplication app)
    {
        var own = app.MapGroup("/api/shop-applications").RequireAuthorization("ShopApplicant");
        own.MapPost("/validate",async (ShopApplicationCheckRequest request,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
        {
            context.Response.Headers.CacheControl="no-store";
            var subject=Subject(context);
            return subject is null ? Results.Forbid() : Results.Ok(await repository.CheckApplicationAsync(subject,request,ct));
        });
        own.MapGet("/draft",async (HttpContext context,PlatformAdminRepository repository,CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl="no-store";
            var subject = Subject(context);
            return subject is null ? Results.Forbid() : Results.Ok(await repository.GetApplicationDraftAsync(subject,ct));
        });
        own.MapPut("/draft",async (SaveShopApplicationDraftRequest request,HttpContext context,PlatformAdminRepository repository,CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl="no-store";
            var subject = Subject(context); if (subject is null) return Results.Forbid();
            try { return Results.Ok(await repository.SaveApplicationDraftAsync(subject,request,ct)); }
            catch (ShopRegistrationException exception) { return Results.Problem(exception.Message,statusCode:exception.StatusCode); }
        });
        own.MapGet("", async (HttpContext context, PlatformAdminRepository repository, CancellationToken ct) =>
        {
            var subject = Subject(context);
            return subject is null ? Results.Forbid() : Results.Ok(await repository.GetApplicationsAsync(subject, ct));
        });
        own.MapPost("", async (SubmitShopApplicationRequest request, HttpContext context, PlatformAdminRepository repository, CancellationToken ct) =>
        {
            var subject = Subject(context);
            if (subject is null) return Results.Forbid();
            try
            {
                var check=await repository.CheckApplicationAsync(subject,PlatformAdminRepository.CheckRequest(request),ct);
                var errors=check.Issues.Where(x=>x.Severity=="error").ToList();
                if(errors.Count>0) return Results.ValidationProblem(errors.GroupBy(x=>x.Field).ToDictionary(x=>x.Key,x=>x.Select(y=>y.Message).ToArray()),
                    title:"申请资料需要修改",detail:"请按字段提示修改后再次提交。",extensions:new Dictionary<string,object?>{{"issues",check.Issues}});
                return Results.Ok(await repository.SubmitApplicationAsync(subject, request, ct));
            }
            catch (ShopRegistrationException exception) { return Results.Problem(exception.Message, statusCode: exception.StatusCode); }
        });

        var review = app.MapGroup("/api/platform/shop-applications").RequireAuthorization("PlatformAdmin");
        review.MapGet("/review-options",async(HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
        {
            context.Response.Headers.CacheControl="no-store";
            if(!await IsAdmin(context,repository,ct))return Results.Forbid();
            return Results.Ok(await repository.GetShopReviewOptionsAsync(ct));
        });
        review.MapGet("/{id:guid}/review-issues",async(Guid id,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
        {
            if(!await IsAdmin(context,repository,ct))return Results.Forbid();
            try{return Results.Ok(await repository.GetApplicationReviewIssuesAsync(id,ct));}
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        });
        review.MapPut("/{id:guid}/location",async(Guid id,ChangeApplicationLocation request,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
        {
            if(!await IsAdmin(context,repository,ct)||Subject(context) is not {} subject)return Results.Forbid();
            try{return Results.Ok(await repository.ChangeApplicationLocationAsync(id,request,subject,Guid.Parse(context.User.FindFirst("global_person_id")!.Value),ct));}
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        });
        review.MapGet("", async (HttpContext context, PlatformAdminRepository repository, IHttpClientFactory clients, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!await IsAdmin(context, repository, ct)) return Results.Forbid();
            var rows = await repository.GetApplicationsAsync(null, ct);
            var names = await ShopApplicantDirectory.GetNamesAsync(rows.Select(row => row.ApplicantSubject), context, clients, configuration, ct);
            return Results.Ok(rows.Select(row => row with { ApplicantUserName = names.GetValueOrDefault(row.ApplicantSubject) }));
        });
        review.MapPost("/{id:guid}/{decision}", async (Guid id, string decision, ReviewShopApplicationRequest request,
            HttpContext context, PlatformAdminRepository repository, IHttpClientFactory clients, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!await IsAdmin(context, repository, ct)) return Results.Forbid();
            if (decision is not ("approve" or "reject")) return Results.NotFound();
            try
            {
                ResolvedShopOwner? resolvedOwner=null;
                if (decision == "approve")
                {
                    var pending = await repository.GetApplicationAsync(id, ct);
                    if (pending.Status == 0)
                    {
                        if(request.Shop is null)throw new ShopRegistrationException("请补齐新建店资料。",400);
                        using var preflight = await SendIdentityAsync(HttpMethod.Post,
                            pending.ApplicantSubject, Guid.Empty, context, clients, configuration, ct);
                        if (!preflight.IsSuccessStatusCode)
                            throw preflight.StatusCode switch
                            {
                                System.Net.HttpStatusCode.BadRequest=>new ShopRegistrationException("申请人不是可开店的有效注册客户，请核对账号是否已注册且未停用。",400),
                                System.Net.HttpStatusCode.Conflict=>new ShopRegistrationException("申请人的内部身份关联异常或与其他账号冲突，请平台维护人员核对。",409),
                                System.Net.HttpStatusCode.Unauthorized=>new ShopRegistrationException("当前审核登录凭据未通过身份服务验证，请刷新登录状态后重试。",401),
                                System.Net.HttpStatusCode.Forbidden=>new ShopRegistrationException("当前审核账号未通过身份服务的平台管理权限检查。",403),
                                _=>new ShopRegistrationException("身份服务暂时异常，尚未完成店主关联，请稍后重试。",503)
                            };
                        resolvedOwner=await preflight.Content.ReadFromJsonAsync<ResolvedShopOwner>(ct)
                            ??throw new ShopRegistrationException("申请人身份服务未返回有效结果，请重试。",503);
                        request=request with{Shop=request.Shop with{OwnerGlobalPersonId=resolvedOwner.GlobalPersonId}};
                    }
                }
                var result = await repository.ReviewApplicationAsync(id, Guid.Parse(context.User.FindFirst("global_person_id")!.Value), request, decision == "approve", ct,resolvedOwner);
                if (result.Status == 1)
                {
                    // SQL registration has committed. A failed Identity call leaves a visible,
                    // retryable authorization step tied to the same shop.
                    try
                    {
                        using var response = await SendIdentityAsync(HttpMethod.Put, result.ApplicantSubject,
                            result.OwnerGlobalPersonId!.Value, context, clients, configuration, ct);
                        if (!response.IsSuccessStatusCode)
                            throw new ShopRegistrationException("店铺已注册，但店主授权尚未完成，请点击“继续授权”重试。", 409);
                    }
                    catch (HttpRequestException)
                    {
                        throw new ShopRegistrationException("店铺已注册，身份服务暂不可用，请稍后继续授权。", 503);
                    }
                    await repository.CompleteApplicationAuthorizationAsync(id, ct);
                    result = result with { Status = 2 };
                }
                return Results.Ok(result);
            }
            catch (ShopRegistrationException exception) { return Results.Problem(exception.Message, statusCode: exception.StatusCode); }
            catch (HttpRequestException) { return Results.Problem("身份服务暂不可用，请稍后刷新申请状态再重试。", statusCode: 503); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.Problem("身份服务超时，请刷新申请状态后继续。", statusCode: 503); }
        });
    }

    private static async Task<HttpResponseMessage> SendIdentityAsync(HttpMethod method, string subject, Guid ownerId,
        HttpContext context, IHttpClientFactory clients, IConfiguration configuration, CancellationToken ct)
    {
        var identity = configuration["Identity:Url"] ?? throw new ShopRegistrationException("尚未配置 Identity:Url。", 503);
        var path = $"{identity.TrimEnd('/')}/api/identity/admin/shop-owners/{Uri.EscapeDataString(subject)}";
        if (method == HttpMethod.Get) path += $"?globalPersonId={ownerId:D}";
        if (method == HttpMethod.Post) path += "/resolve";
        using var message = new HttpRequestMessage(method, path);
        message.Headers.Authorization = AuthenticationHeaderValue.Parse(context.Request.Headers.Authorization.ToString());
        if (method == HttpMethod.Put) message.Content = JsonContent.Create(new { globalPersonId = ownerId });
        return await clients.CreateClient("ShopOwnerAuthorization").SendAsync(message, ct);
    }

    private static string? Subject(HttpContext context)
        => context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private static Task<bool> IsAdmin(HttpContext context, PlatformAdminRepository repository, CancellationToken ct)
        => Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var id)
            ? repository.IsPlatformAdminAsync(id, ct) : Task.FromResult(false);
}
