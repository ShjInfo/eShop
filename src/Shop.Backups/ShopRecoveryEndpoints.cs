using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace eShop.Shop.Backups;

public static class ShopRecoveryEndpoints
{
    public static void MapShopRecovery(this IEndpointRouteBuilder routes,string prefix,
        Func<HttpContext,CancellationToken,Task<BackupTarget>> targetReader,
        Func<HttpContext,CancellationToken,Task<bool>> administrator)
    {
        var group=routes.MapGroup(prefix).RequireAuthorization();
        group.AddEndpointFilter(async(invocation,next)=>
        {
            var c=invocation.HttpContext;c.Response.Headers.CacheControl="no-store";
            if(!Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var actor)||actor==Guid.Empty)return Results.Forbid();
            try
            {
                var target=await targetReader(c,c.RequestAborted);var admin=await administrator(c,c.RequestAborted);
                var registered=c.User.IsInRole("Registered")&&!c.User.IsInRole("Guests")&&c.User.HasClaim("scope","shops");
                if(!admin&&(!registered||actor!=target.OwnerId))return Results.Forbid();
                c.Items[typeof(RecoveryScope)]=new RecoveryScope(target,actor,admin);
                return await next(invocation);
            }
            catch(UnauthorizedAccessException){return Results.Forbid();}
            catch(ArgumentException error){return Results.Problem(error.Message,statusCode:400);}
            catch(InvalidOperationException error){return Results.Problem(error.Message,statusCode:409);}
            catch(Exception error)when(error is IOException or System.Security.Cryptography.CryptographicException or Npgsql.NpgsqlException)
            {return Results.Problem("备份或恢复服务暂不可用，请检查服务状态；未重置营业数据。",statusCode:503);}
        });
        RecoveryScope Scope(HttpContext c)=>(RecoveryScope)c.Items[typeof(RecoveryScope)]!;
        group.MapGet("",(HttpContext c,BackupCoordinator coordinator)=>coordinator.Status(Scope(c).Target,Scope(c).Administrator));
        group.MapPut("/policy",async(HttpContext c,BackupPolicy policy,ShopBackupEngine engine)=>
            Results.Ok(await engine.ConfigureAsync(Scope(c).Target,policy,c.RequestAborted)));
        group.MapPost("/backup",(HttpContext c,BackupCoordinator coordinator,ShopBackupEngine engine)=>
        {
            var s=Scope(c);coordinator.Queue(s.Target,"手动备份",async ct=>{await engine.BackupAsync(s.Target,ct);});
            return Results.Accepted(value:coordinator.Status(s.Target,s.Administrator));
        });
        group.MapPost("/cloud",async(HttpContext c,CloudStorageInput input,ShopBackupEngine engine)=>
        {
            var s=Scope(c);if(s.Actor!=s.Target.OwnerId)return Results.Forbid();
            return Results.Ok(await engine.ConfigureCloudAsync(s.Target,input,c.RequestAborted));
        });
        group.MapPost("/backups/{id:guid}/verify",(HttpContext c,Guid id,BackupCoordinator coordinator,ShopBackupEngine engine)=>
        {
            var s=Scope(c);coordinator.Queue(s.Target,"隔离恢复验证",async ct=>{await engine.VerifyAsync(s.Target,id,ct);});
            return Results.Accepted(value:coordinator.Status(s.Target,s.Administrator));
        });
        group.MapGet("/key",async(HttpContext c,ShopBackupEngine engine)=>
        {
            var s=Scope(c);if(s.Actor!=s.Target.OwnerId)return Results.Forbid();
            return Results.Ok(await engine.ExportKeyAsync(s.Target,c.RequestAborted));
        });
        group.MapPost("/key-saved",async(HttpContext c,ShopBackupEngine engine,BackupCoordinator coordinator)=>
        {
            var s=Scope(c);if(s.Actor!=s.Target.OwnerId)return Results.Forbid();
            await engine.MarkKeySavedAsync(s.Target,c.RequestAborted);return Results.Ok(coordinator.Status(s.Target,s.Administrator));
        });
        group.MapPost("/cases",async(HttpContext c,RecoverySubmission input,ShopBackupEngine engine)=>
            Results.Ok(await engine.SubmitAsync(Scope(c).Target,Scope(c).Actor,input,c.RequestAborted)));
        group.MapPost("/cases/{id:guid}/decision",async(HttpContext c,Guid id,RecoveryDecision input,ShopBackupEngine engine)=>
            Results.Ok(await engine.DecideAsync(Scope(c).Target,Scope(c).Actor,Scope(c).Administrator,id,input,c.RequestAborted)));
        group.MapPost("/cases/{id:guid}/prepare",(HttpContext c,Guid id,RecoveryDecision input,ShopBackupEngine engine,BackupCoordinator coordinator)=>
        {
            var s=Scope(c);if(!s.Administrator)return Results.Forbid();
            coordinator.Queue(s.Target,"准备隔离恢复候选库",async ct=>{await engine.PrepareRecoveryAsync(s.Target,s.Actor,true,id,input.Revision,ct);});
            return Results.Accepted(value:coordinator.Status(s.Target,true));
        });
        group.MapPost("/cases/{id:guid}/execute",(HttpContext c,Guid id,RecoveryDecision input,ShopBackupEngine engine,BackupCoordinator coordinator)=>
        {
            var s=Scope(c);if(!s.Administrator)return Results.Forbid();
            coordinator.Queue(s.Target,"正式恢复切换",async ct=>{await engine.ExecuteRecoveryAsync(s.Target,s.Actor,true,id,input.Revision,ct);});
            return Results.Accepted(value:coordinator.Status(s.Target,true));
        });
    }
    private sealed record RecoveryScope(BackupTarget Target,Guid Actor,bool Administrator);
}
