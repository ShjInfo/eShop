using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace eShop.WebApp.Services.Commerce;

internal static class RentalParticipantEndpoints
{
    public static void MapRentalParticipantSimulation(this WebApplication app)
    {
        var group=app.MapGroup("/demo/rental-orders/{key:guid}").RequireAuthorization();
        group.MapPost("/actions",async(Guid key,HttpContext http,IAntiforgery antiforgery,IConfiguration configuration,
            IWebHostEnvironment environment,WebStoreContext context,WebWorkspaceContext workspace)=>
        {
            http.Response.Headers.CacheControl="no-store";
            var store=RentalSimulationStore.Open(configuration,environment);
            if(store?.Accounts is not {} accounts)return Results.NotFound();
            if(!http.Request.HasFormContentType)return Results.BadRequest();
            try
            {
                var actor=await RentalActor.ReadAsync(accounts,http,context,workspace);
                await antiforgery.ValidateRequestAsync(http);
                var form=await http.Request.ReadFormAsync(http.RequestAborted);
                if(form["Action"].Count!=1||!Enum.TryParse<RentalParticipantAction>(form["Action"],out var action)
                    ||!Enum.IsDefined(action)||!int.TryParse(form["Revision"],out var revision))
                    return Results.BadRequest("无法识别模拟操作。");
                Guid? checklist=Guid.TryParse(form["Checklist"],out var id)?id:null;
                var evidence=action is RentalParticipantAction.UploadEvidence or RentalParticipantAction.UploadRepairEvidence
                    ?await RentalEvidence.ReadAsync(form.Files.GetFile("Evidence"),actor.Subject,
                        action==RentalParticipantAction.UploadRepairEvidence,http.RequestAborted):null;
                await store.ApplyParticipantAsync(key,actor,revision,action,checklist,evidence,form["Reason"].ToString(),http.RequestAborted);
                return Results.LocalRedirect($"/demo/rental-orders/{key:D}");
            }
            catch(AntiforgeryValidationException){return Results.BadRequest("账号或会话已切换，请重新打开订单。");}
            catch(InvalidDataException){return Results.BadRequest("凭据表单无效或超过大小限制。");}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(IOException){return Results.Problem("模拟订单保存结果尚未确认，请重新打开订单。",statusCode:503);}
        }).WithMetadata(new RequestSizeLimitAttribute(80*1024),new RequestFormLimitsAttribute {MultipartBodyLengthLimit=RentalEvidence.Limit});

        group.MapGet("/evidence/{id:guid}",async(Guid key,Guid id,HttpContext http,IConfiguration configuration,
            IWebHostEnvironment environment,WebStoreContext context,WebWorkspaceContext workspace)=>
        {
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            var store=RentalSimulationStore.Open(configuration,environment);
            if(store?.Accounts is not {} accounts)return Results.NotFound();
            try
            {
                var actor=await RentalActor.ReadAsync(accounts,http,context,workspace);
                var order=await store.GetParticipantOrderAsync(key,actor,http.RequestAborted);
                var file=(order.HandoverChecklist?.Evidence??[]).Concat(order.ReturnChecklist?.Evidence??[]).SingleOrDefault(x=>x.Id==id);
                return file is null?Results.NotFound():Results.File(file.Bytes,file.MediaType,file.FileName);
            }
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
            catch(IOException){return Results.StatusCode(503);}
        });
    }
}
