using System.Globalization;
using System.Net;
using eShop.StoreCommerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Commerce;

public static class WebTranscriptIntake
{
    public static string Url(Guid draft,Guid? request=null)=>$"/demo/listing-trial/S22/{draft:D}/recording"+
        (request is { } key?$"?request={key:D}":"");

    internal static void MapTranscriptIntake(this WebApplication app)
    {
        app.MapPost("/demo/listing-trial/S22/{draft:guid}/recording/{action}",async(Guid draft,string action,
            HttpContext http,IWebHostEnvironment env,IConfiguration config,IAntiforgery antiforgery,WebStoreClient store)=>
        {
            var shop=config.GetValue<int>("ServiceAgreementPreview:SampleServiceShopId");
            if(!env.IsDevelopment() || shop<=0) return Results.NotFound();
            http.Response.Headers.CacheControl="private, no-store";
            var page=Url(draft);
            try
            {
                await antiforgery.ValidateRequestAsync(http);
                var form=await http.Request.ReadFormAsync(http.RequestAborted);
                if(!Guid.TryParse(form["request"],out var request) || request==Guid.Empty) return Results.BadRequest();
                if(action=="upload")
                {
                    if(form["consent"]!="yes" || !int.TryParse(form["hours"],out var hours))
                        throw new InvalidDataException("请确认原录音授权并选择有效期。");
                    if(form.Files.GetFile("recording") is not {Length:>0 and <=TranscriptIntake.MaxAudioBytes} file ||
                        !Path.GetExtension(file.FileName).Equals(".wav",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(TranscriptIntake.FormatHint);
                    await using var stream=file.OpenReadStream();
                    var bytes=await TranscriptIntake.ReadAudioAsync(stream,http.RequestAborted);
                    var uploaded=await store.UploadTranscriptAsync(shop,draft,new(request,form["scope"].ToString(),hours,true,Convert.ToBase64String(bytes)));
                    return Results.Redirect(Url(draft,uploaded.RequestKey));
                }
                page=Url(draft,request);
                var view=await store.TranscriptIntakeAsync(shop,draft,request);
                if(view.OrderKey is { } existing) return Results.Redirect(WebStoreDisplay.OrderUrl(shop,existing));
                if(view.Expired || view.QuoteKey is not { } quote ||
                    !Guid.TryParse(form["quote"],out var shownQuote) || shownQuote!=quote ||
                    !decimal.TryParse(form["total"],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var total) || total!=view.Total)
                    throw new InvalidDataException("报价或授权状态已变化，请刷新后核对。");
                if(action=="approve")
                {
                    await store.ConfirmListingTrialQuoteAsync(shop,"S22",quote,total);
                    return Results.Redirect(page);
                }
                if(action=="checkout" && view.Approved && Guid.TryParse(form["order"],out var key) && key!=Guid.Empty)
                {
                    var order=await store.CheckoutListingTrialAsync(shop,"S22",draft,quote,new(key,0,total));
                    return Results.Redirect(WebStoreDisplay.OrderUrl(shop,order.RequestId));
                }
                return Results.BadRequest();
            }
            catch(AntiforgeryValidationException){return Results.BadRequest();}
            catch(WebWorkspaceException error) when(error.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {return Results.StatusCode((int)error.Status);}
            catch(WebWorkspaceException error){return Notice(error.Message);}
            catch(InvalidDataException error){return Notice(error.Message);}
            catch(HttpRequestException){return Notice("暂时无法办理，请刷新核对当前状态。");}

            IResult Notice(string message)=>Results.Redirect(page+(page.Contains('?')?"&":"?")+"notice="+Uri.EscapeDataString(message));
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(3_100_000)).RequireAuthorization();

        app.MapGet("/user/transcripts/{shop:int}/{order:guid}/{line:guid}/{version:guid}",async(
            int shop,Guid order,Guid line,Guid version,HttpContext http,WebStoreClient store)=>
        {
            http.Response.Headers.CacheControl="private, no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            try
            {
                var asset=await store.ReadTranscriptAssetAsync(shop,order,line,version);
                return Results.Text(asset.Text,"text/plain; charset=utf-8");
            }
            catch(WebWorkspaceException error){return Results.StatusCode((int)error.Status);}
        }).RequireAuthorization();
    }
}

public sealed partial class WebStoreClient
{
    internal Task<TranscriptIntakePlan> TranscriptPlanAsync(int shop,Guid draft)=>
        ReadAsync<TranscriptIntakePlan>(TranscriptIntake.Path(shop,draft));
    internal Task<TranscriptIntakeState> TranscriptIntakeAsync(int shop,Guid draft,Guid request)=>
        ReadAsync<TranscriptIntakeState>($"{TranscriptIntake.Path(shop,draft)}/{request:D}");
    internal Task<TranscriptIntakeState> UploadTranscriptAsync(int shop,Guid draft,TranscriptUpload input)=>
        WriteAsync<TranscriptIntakeState>(HttpMethod.Post,TranscriptIntake.Path(shop,draft),input);
    internal Task<TranscriptAsset> ReadTranscriptAssetAsync(int shop,Guid order,Guid line,Guid version)=>
        ReadAsync<TranscriptAsset>(TranscriptIntake.DeliveryPath(shop,order,line,version));
}
