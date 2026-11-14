using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using eShop.ServiceDefaults;
using eShop.SelfHosting;
namespace eShop.PlatformAdmin.API;
public static class SelfHostedEndpoints
{
    public static void MapSelfHosting(this WebApplication app)
    {
        app.MapPost("/api/shop-applications/{applicationId:guid}/installation-config",async(Guid applicationId,HttpContext context,PlatformAdminRepository repo,SelfHostedPackage packages,CancellationToken ct)=>
        {
            context.Response.Headers.CacheControl="no-store";
            try
            {
                if(await PlatformMessageAccess.CheckAsync(context) is {} denied)return denied;
                var subject=context.User.FindFirst("sub")?.Value??context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value??"";
                var a=await repo.GetApplicationAsync(applicationId,ct);
                if(a.ShopId is null)return Results.Forbid();
                if(!(await context.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(context.User,
                    new OwnedResource(ApplicantSubject:a.ApplicantSubject,Active:a.Status==2&&a.HostingMode=="self"&&a.ShopId.HasValue),
                    OwnershipRequirement.ApplicationOwner)).Succeeded)return Results.Forbid();
                var manifest=await packages.CreateConfigurationAsync(a.ShopId.Value,subject,ct);
                return Results.File(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifest),"application/json",$"shop-{a.ShopId}-installation.json");
            }
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        }).RequireAuthorization("ShopApplicant");

        app.MapGet("/api/shop-installation/releases/current",async(HttpContext context,SelfHostedPackage packages,CancellationToken ct)=>
        {
            context.Response.Headers.CacheControl="no-cache";
            try{return Results.Ok(await packages.GetCurrentAsync(ct));}
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        });
        app.MapGet("/api/shop-installation/releases/{id}/package",async(string id,HttpContext context,SelfHostedPackage packages,CancellationToken ct)=>
        {
            var package=await packages.FindAsync(id,ct);if(package is null)return Results.NotFound();
            context.Response.Headers.CacheControl="public,max-age=31536000,immutable";
            return Results.File(package.Path,"application/zip",package.Release.FileName,
                enableRangeProcessing:true,entityTag:new Microsoft.Net.Http.Headers.EntityTagHeaderValue('"'+package.Release.Sha256+'"'));
        });
        app.MapPost("/api/shop-applications/{id:guid}/installation-package",()=>Results.Problem("请更新客户端，分别下载通用安装包和领取本店配置文件。",statusCode:410)).RequireAuthorization("ShopApplicant");

        app.MapPost("/api/self-hosting/{id:int}/{generation:guid}/report",async(int id,Guid generation,AgentReport report,HttpContext context,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(!await AgentAllowed(context,repo,id,generation,ct))return Results.Unauthorized();
            if(report.Stage is not ("Installing" or "Initialized" or "Failed"))return Results.BadRequest();
            await repo.SetDeploymentAsync(id,generation,report.Stage,report.Stage=="Failed"?"本机安装或运行失败，请查看本机安装日志后重试。":null,ct);
            return Results.NoContent();
        });
        app.MapPost("/api/self-hosting/{id:int}/{generation:guid}/poll",async(int id,Guid generation,HttpContext context,PlatformAdminRepository repo,SelfHostedProxy proxy,CancellationToken ct)=>
        {
            context.Response.Headers.CacheControl="no-store";
            if(!await AgentAllowed(context,repo,id,generation,ct))return Results.Unauthorized();
            var job=await proxy.PollAsync(id,generation,ct);
            return job is null?Results.NoContent():Results.Ok(job);
        });
        app.MapPost("/api/self-hosting/{id:int}/{generation:guid}/complete",async(int id,Guid generation,AgentReply reply,HttpContext context,PlatformAdminRepository repo,SelfHostedProxy proxy,CancellationToken ct)=>
        {
            if(!await AgentAllowed(context,repo,id,generation,ct))return Results.Unauthorized();
            try{await proxy.CompleteAsync(id,generation,reply,ct);return Results.NoContent();}
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        });
        app.MapPost("/api/self-hosting/{id:int}/{generation:guid}/pos-events/lease",
            async (int id, Guid generation, HttpContext context, PlatformAdminRepository repo, CancellationToken ct) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                if (!await AgentAllowed(context, repo, id, generation, ct)) return Results.Unauthorized();
                var lease = await repo.LeasePosChannelEventAsync(id, generation, ct);
                return lease is null ? Results.NoContent() : Results.Ok(lease);
            });
        app.MapPost("/api/self-hosting/{id:int}/{generation:guid}/pos-events/{inboxId:long}/complete",
            async (int id, Guid generation, long inboxId, PosChannelCompletion completion, HttpContext context,
                PlatformAdminRepository repo, CancellationToken ct) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                if (!await AgentAllowed(context, repo, id, generation, ct)) return Results.Unauthorized();
                if (completion.Result is not (null or "Applied" or "Rejected")) return Results.BadRequest();
                return await repo.CompletePosChannelEventAsync(id, generation, inboxId, completion.LeaseKey, completion.Result, ct)
                    ? Results.NoContent() : Results.Conflict();
            });

        app.MapMethods("/api/self-hosted/shops/{id:int}/proxy/{**path}",["GET","POST","PUT","DELETE"],async(int id,string? path,HttpContext context,PlatformAdminRepository repo,SelfHostedProxy proxy,CancellationToken ct)=>
        {
            var management=!HttpMethods.IsGet(context.Request.Method)||context.Request.Query["includeUnpublished"].Any(value=>bool.TryParse(value,out var yes)&&yes);
            context.Response.Headers.CacheControl="no-store";
            try
            {
                var shop=(await repo.GetManagedShopsAsync(id,ct)).SingleOrDefault();
                if(management&&!(await context.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(context.User,
                    await repo.GetShopOwnershipAsync(id,ct),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
                if(shop is null||shop.IsDisabled||shop.HostingMode!="self"||shop.ApplicationStatus!=2)return Results.Problem("店铺暂不可访问。",statusCode:423);
                if(context.Request.ContentLength>5*1024*1024)return Results.StatusCode(413);
                using var body=new MemoryStream();var buffer=new byte[81920];int count;
                while((count=await context.Request.Body.ReadAsync(buffer,ct))>0)
                {if(body.Length+count>5*1024*1024)return Results.StatusCode(413);body.Write(buffer,0,count);}
                var request=new AgentJob(Guid.NewGuid(),context.Request.Method,"/"+path+context.Request.QueryString,context.Request.Headers.Authorization.ToString(),context.Request.ContentType,body.ToArray());
                var reply=await proxy.ForwardAsync(id,request,ct);
                context.Response.StatusCode=reply.Status;
                context.Response.Headers["X-Content-Type-Options"]="nosniff";
                var type=reply.ContentType?.Split(';')[0].Trim().ToLowerInvariant();
                var safeType=type is "application/json" or "text/plain" or "image/png" or "image/jpeg" or "image/webp"?reply.ContentType:"application/octet-stream";
                return Results.Bytes(reply.Body,safeType);
            }
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        }).RequireAuthorization("ShopApplicant");
    }
    private static Task<bool> AgentAllowed(HttpContext c,PlatformAdminRepository repo,int id,Guid generation,CancellationToken ct)
        =>repo.ValidateAgentAsync(id,generation,c.Request.Headers["X-Shop-Agent-Key"].ToString(),ct);
}
