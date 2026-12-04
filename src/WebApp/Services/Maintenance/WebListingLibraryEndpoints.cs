using eShop.StoreCommerce;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace eShop.WebApp.Services.Maintenance;

public static class WebListingLibraryEndpoints
{
    public const string Root = "/maintenance/listing-library";
    public static string Page(string code,int version) => $"{Root}/{Uri.EscapeDataString(code)}/{version}";

    public static void MapWebListingLibrary(this WebApplication app)
    {
        app.MapGet(Root+"/{code}/{version:int}/images/{key:guid}",async(string code,int version,Guid key,HttpContext http,
            WebMaintenanceService maintenance,WebStoreClient client) =>
        {
            try
            {
                await maintenance.Scope("listing-templates");
                http.Response.Headers.CacheControl="private, no-store";
                http.Response.Headers.XContentTypeOptions="nosniff";
                var image=await client.ListingLibraryPhotoAsync(code,version,key);
                return Results.Bytes(image.Bytes,image.Mime);
            }
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
        }).RequireAuthorization();
        app.MapPost(Root+"/{code}/{version:int}/{operation}",async(string code,int version,string operation,HttpContext http,
            IAntiforgery antiforgery,WebMaintenanceService maintenance,WebStoreClient client) =>
        {
            try
            {
                await antiforgery.ValidateRequestAsync(http);
                await maintenance.Scope("listing-templates");
                var form=await http.Request.ReadFormAsync(http.RequestAborted);
                if(operation=="copy")
                {
                    var copy=await client.CopyListingLibraryVersionAsync(new(code,version,form["NewCode"].ToString()));
                    return Results.LocalRedirect(Page(copy.Template.Code,copy.Template.Version)+"?saved=true");
                }
                if(!long.TryParse(form["Revision"],out var revision))return Results.BadRequest("请重新打开模板版本。");
                switch(operation)
                {
                    case "edit":
                        var current=await client.ListingLibraryVersionAsync(code,version);
                        var fields=current.Template.Fields.Select(f=>f with { Label=form[$"Field.{f.Key}"].ToString() }).ToList();
                        if(!string.IsNullOrWhiteSpace(form["AdditionalKey"])||!string.IsNullOrWhiteSpace(form["AdditionalLabel"]))
                            fields.Add(new(form["AdditionalKey"].ToString().Trim(),form["AdditionalLabel"].ToString(),"text",false));
                        await client.EditListingLibraryVersionAsync(code,version,new(revision,form["Name"].ToString(),form["Example"].ToString(),fields.ToArray()));
                        break;
                    case "upload":
                        if(form.Files.GetFile("Image") is not { Length:>0 } file || file.Length>ListingGallery.ImageByteLimit)
                            return Results.BadRequest("请选择不超过 10 MB 的示例图片。");
                        await using(var stream=file.OpenReadStream())
                            await client.UploadListingLibraryPhotoAsync(code,version,revision,form["ImageName"].ToString(),stream);
                        break;
                    case "remove":
                        if(!Guid.TryParse(form["ImageKey"],out var key))return Results.BadRequest("请核对示例图。");
                        await client.RemoveListingLibraryPhotoAsync(code,version,key,revision);
                        break;
                    case "cover":
                        if(!Guid.TryParse(form["ImageKey"],out var cover))return Results.BadRequest("请核对示例主图。");
                        await client.SetListingLibraryCoverAsync(code,version,cover,revision);
                        break;
                    case "state":
                        var ids=new List<int>();
                        foreach(var token in form["ShopIds"].ToString().Split([',','，',' '],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
                        {
                            if(!int.TryParse(token,out var shop))return Results.BadRequest("请用逗号分隔店铺编号。");
                            ids.Add(shop);
                        }
                        await client.ChangeListingLibraryVersionAsync(code,version,new(revision,form["Action"].ToString(),form["Reason"].ToString(),ids.ToArray()));
                        break;
                    default:
                        return Results.NotFound();
                }
                return Results.LocalRedirect(Page(code,version)+"?saved=true");
            }
            catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请重新打开。");}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(e is HttpRequestException or TaskCanceledException){return Results.Problem("操作结果尚未确认，请返回查看当前版本。",statusCode:503);}
        }).RequireAuthorization().WithMetadata(new RequestSizeLimitAttribute(ListingGallery.ImageByteLimit+65536));
    }
}
