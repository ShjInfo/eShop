using System.Globalization;
using System.Net;
using eShop.StoreCommerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace eShop.WebApp.Services.Commerce;

public static class WebListingExtras
{
    public static string PageUrl(string kind,string id,string section)=>
        $"/operations/listing-extras/{Uri.EscapeDataString(kind)}/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(section)}";

    public static string ImageUrl(string kind,string id,Guid image)=>
        $"/operations/listing-photos/{Uri.EscapeDataString(kind)}/{Uri.EscapeDataString(id)}/{image:D}";

    public static string Purpose(string action,string kind,string id)=>$"listing-{action}:{kind}:{id}";

    public static void MapListingExtras(this WebApplication app)
    {
        app.MapServiceFulfillment();
        app.MapTranscriptIntake();
        app.MapGet("/demo/listing-trial/{category}/{draft:guid}/cover",async(string category,Guid draft,HttpContext http,
            IWebHostEnvironment environment,IConfiguration config,WebStoreClient store)=>
        {
            http.Response.Headers.CacheControl="private, no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            var shop=config.GetValue<int>("ServiceAgreementPreview:SampleServiceShopId");
            if(!environment.IsDevelopment() || shop<=0 || category is not ("G08" or "G09" or "G10" or "G11" or "S19" or "S20" or "S21" or "S22" or "S23" or "S24" or "S26" or "S27" or "S29" or "S30" or "S31" or "S32")) return Results.NotFound();
            try
            {
                var photo=await store.ListingTrialCoverAsync(shop,category,draft);
                return Results.Bytes(photo.Bytes,photo.Mime);
            }
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
            catch(HttpRequestException){return Results.StatusCode(503);}
        }).RequireAuthorization();

        app.MapGet("/demo/piece-laundry/{draft:guid}/cover",async(Guid draft,HttpContext http,IWebHostEnvironment environment,
            IConfiguration config,WebStoreClient store)=>
        {
            http.Response.Headers.CacheControl="private, no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            var shop=config.GetValue<int>("ServiceAgreementPreview:SampleServiceShopId");
            if(!environment.IsDevelopment() || shop<=0 || draft==Guid.Empty) return Results.NotFound();
            try
            {
                var photo=await store.LaundryCoverAsync(shop,draft);
                return Results.Bytes(photo.Bytes,photo.Mime);
            }
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
            catch(HttpRequestException){return Results.StatusCode(503);}
        }).RequireAuthorization();

        app.MapGet("/demo/appliance-inspection/cover",async(HttpContext http,IWebHostEnvironment environment,
            IConfiguration config,WebStoreClient store)=>
        {
            http.Response.Headers.CacheControl="private, no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            var shop=config.GetValue<int>("ServiceAgreementPreview:ApplianceRepairShopId");
            var draft=config.GetValue<Guid>("ServiceAgreementPreview:ApplianceInspectionDraftKey");
            if(!environment.IsDevelopment() || shop<=0 || draft==Guid.Empty ||
                !config.GetValue<bool>("ServiceAgreementPreview:ApplianceRepairOrdersEnabled")) return Results.NotFound();
            try
            {
                var photo=await store.RepairInspectionCoverAsync(shop,draft);
                return Results.Bytes(photo.Bytes,photo.Mime);
            }
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
            catch(HttpRequestException){return Results.StatusCode(503);}
        }).RequireAuthorization();

        app.MapGet("/operations/listing-photos/{kind}/{id}/{key:guid}",
            async(string kind,string id,Guid key,HttpContext http,WebWorkspaceContext workspace,WebStoreContext context,WebStoreClient store)=>
        {
            http.Response.Headers.CacheControl="private, no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            try
            {
                var shop=await OwnerAsync(workspace,context);
                var photo=await store.ListingPhotoAsync(shop.ShopId,kind,id,key);
                return Results.Bytes(photo.Bytes,photo.Mime);
            }
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
            catch(HttpRequestException){return Results.StatusCode(503);}
        }).RequireAuthorization();

        app.MapGet("/operations/listing-samples/{kind}/{id}/{key:guid}",
            async(string kind,string id,Guid key,HttpContext http,WebWorkspaceContext workspace,WebStoreContext context,WebStoreClient store)=>
        {
            http.Response.Headers.CacheControl="private, no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            try
            {
                var shop=await OwnerAsync(workspace,context);
                var photo=await store.ListingSamplePhotoAsync(shop.ShopId,kind,id,key);
                return Results.Bytes(photo.Bytes,photo.Mime);
            }
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
            catch(HttpRequestException){return Results.StatusCode(503);}
        }).RequireAuthorization();

        app.MapPost("/operations/listing-extras/{kind}/{id}/save/{action}",
            async(string kind,string id,string action,HttpContext http,IAntiforgery anti,WebWorkspaceContext workspace,
                WebStoreContext context,WebStoreForms forms,WebStoreClient store)=>
        {
            if(action is not ("upload" or "sample" or "gallery" or "agreement"))return Results.NotFound();
            try
            {
                await anti.ValidateRequestAsync(http);
                var scope=await OwnerAsync(workspace,context);
                var form=await http.Request.ReadFormAsync(http.RequestAborted);
                var intent=forms.Read(form["Token"],scope,Purpose(action,kind,id));
                if(action=="upload")
                {
                    var file=form.Files.GetFile("Image");
                    if(file is null||file.Length<=0||file.Length>ListingGallery.ImageByteLimit)
                        return Results.BadRequest("请选择不超过 10 MB 的图片。");
                    using var buffer=new MemoryStream();
                    await file.CopyToAsync(buffer,http.RequestAborted);
                    await store.UploadListingPhotoAsync(scope.ShopId,kind,id,intent.OrderId,intent.Revision,buffer.ToArray());
                }
                else if(action=="sample")
                    await store.AddListingSampleAsync(scope.ShopId,kind,id,intent.OrderId,intent.Revision);
                else if(action=="gallery")
                {
                    var current=await store.ListingGalleryAsync(scope.ShopId,kind,id);
                    if(current.Revision!=intent.Revision)
                        return Results.Conflict("图集已变化，请重新打开后整理。");
                    var selection=ReadSelection(form,current);
                    if(selection is null)return Results.BadRequest("请核对图片顺序。主图可以更换，移除后请重新选择。");
                    await store.SaveListingGalleryAsync(scope.ShopId,kind,id,selection);
                }
                else
                    await store.SaveListingAgreementAsync(scope.ShopId,kind,id,
                        new(form["Title"].ToString(),form["Body"].ToString(),intent.Revision));
                var section=action=="agreement"?"agreement":"gallery";
                return Results.LocalRedirect(PageUrl(kind,id,section)+"?saved=true");
            }
            catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请刷新后重试。");}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(e is HttpRequestException or TaskCanceledException)
            {return Results.Problem("保存结果尚未确认，请返回查看最新资料。",statusCode:503);}
        }).RequireAuthorization().WithMetadata(new RequestSizeLimitAttribute(ListingGallery.ImageByteLimit+64*1024));
    }

    private static SaveListingGallery? ReadSelection(IFormCollection form,ListingGallery current)
    {
        var keys=current.Images.Select(x=>x.ImageKey).ToHashSet();
        var removed=new HashSet<Guid>();
        foreach(var value in form["Remove"])
        {
            if(!Guid.TryParse(value,out var key)||!keys.Contains(key))return null;
            removed.Add(key);
        }
        var ordered=new List<(Guid Key,int Order)>();
        foreach(var image in current.Images.Where(x=>!removed.Contains(x.ImageKey)))
        {
            if(!int.TryParse(form[$"Order.{image.ImageKey:D}"],NumberStyles.None,CultureInfo.InvariantCulture,out var position)
                ||position is <1 or >ListingGallery.ImageLimit)return null;
            ordered.Add((image.ImageKey,position));
        }
        Guid? primary=null;
        if(ordered.Count>0)
        {
            if(!Guid.TryParse(form["Primary"],out var key)||!ordered.Any(x=>x.Key==key))return null;
            primary=key;
        }
        return new(current.Revision,ordered.OrderBy(x=>x.Order).Select(x=>x.Key).ToArray(),primary);
    }

    private static async Task<WebStoreScope> OwnerAsync(WebWorkspaceContext workspace,WebStoreContext context)
    {
        var state=await workspace.GetAsync();
        if(state.OperationShop is not{CanManage:true,Role:"Owner"} shop)
            throw new WebWorkspaceException(HttpStatusCode.Forbidden,"仅当前店主可编辑本店模板和草稿。");
        return new(context.Account().Subject,shop.Id,shop.Name);
    }
}
