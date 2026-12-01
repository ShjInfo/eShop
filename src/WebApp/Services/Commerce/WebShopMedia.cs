using System.Net;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Commerce;
public sealed record WebStorefrontProduct(int Id,string Name,decimal Price){public Guid? ImageKey{get;init;}}
public sealed record WebStorefrontSlideSelection(int ProductId,Guid? ImageKey=null);
public sealed record WebStorefront(Guid Revision,Guid? LogoKey,Guid? CoverKey,string? Announcement,string? ThemeColor,WebStorefrontProduct[] Featured,bool Hidden=false,string? ModerationReason=null){public WebStorefrontProduct[] Slides{get;init;}=[];}
public sealed record WebStorefrontSave(Guid Revision,string? Announcement,string? ThemeColor,int[] FeaturedProductIds,Guid? LogoKey,Guid? CoverKey,byte[]? LogoUpload=null,byte[]? CoverUpload=null);
public sealed record WebStorefrontFeaturedSave(Guid Revision,int[] ProductIds,WebStorefrontSlideSelection[]? Slides=null);
public sealed record WebStorefrontFeaturedOption(int Id,string Name,Guid? ImageKey=null,string? ImageLabel=null){
    public string Value=>$"{Id}:{(ImageKey is {} key?key.ToString("D"):"main")}";
    public string Label=>Name+" · "+(ImageLabel??"当前主图");
}
public static class WebShopMedia
{
    public static void MapShopMedia(this WebApplication app){
        app.MapPost("/operations/media/featured",async(HttpContext http,IAntiforgery anti,WebWorkspaceContext workspace,WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>{
            try{
                await anti.ValidateRequestAsync(http);var scope=await Owner(workspace,context);var form=await http.Request.ReadFormAsync();
                var intent=forms.Read(form["Token"],scope,"storefront-featured");
                var slides=new List<WebStorefrontSlideSelection>();
                foreach(var value in form["Slide"]){
                    if(string.IsNullOrWhiteSpace(value))continue;var parts=value!.Split(':',2);
                    if(parts.Length!=2||!int.TryParse(parts[0],out var id)||id<=0)return Results.BadRequest("请选择有效商品图片。");
                    Guid? key=null;if(parts[1]!="main"){if(!Guid.TryParse(parts[1],out var image)||image==Guid.Empty)return Results.BadRequest("请选择有效商品图片。");key=image;}
                    slides.Add(new(id,key));
                }
                if(slides.Count>6||slides.Distinct().Count()!=slides.Count)return Results.BadRequest("请选择最多六张不重复的商品图片。");
                await client.SaveFeaturedAsync(scope.ShopId,new(intent.OrderId,slides.Select(x=>x.ProductId).Distinct().ToArray(),slides.ToArray()));
                return Results.LocalRedirect("/operations/storefront?featuredSaved=true#featured-carousel");
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请刷新后保存。");}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(e is HttpRequestException or TaskCanceledException){return Results.Problem("保存结果尚未确认，请返回查看当前轮播配置。",statusCode:503);}
        }).RequireAuthorization();
        app.MapGet("/operations/media/product/{product:int}/gallery/{key:guid}",async(int product,Guid key,HttpContext http,WebWorkspaceContext workspace,WebStoreContext context,WebStoreClient client)=>{
            http.Response.Headers.CacheControl="private, no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            try{var scope=await Owner(workspace,context);var image=await client.GalleryImageAsync(scope.ShopId,product,key);return Results.Bytes(image.Bytes,image.Mime);}
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
        }).RequireAuthorization();
        app.MapPost("/operations/media/gallery",async(HttpContext http,IAntiforgery anti,WebWorkspaceContext workspace,WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>{
            try{
                await anti.ValidateRequestAsync(http);var scope=await Owner(workspace,context);var form=await http.Request.ReadFormAsync();var upload=form["Action"]=="upload";
                var intent=forms.Read(form["Token"],scope,upload?"gallery-upload":"gallery-save");var product=await client.OperationProductAsync(scope.ShopId,intent.ProductId);
                if(product.ProductKey!=intent.ProductKey)return Results.Conflict("商品已变化，请重新打开图片。 ");
                var current=await client.GalleryAsync(scope.ShopId,product.Id);
                if(upload){
                    var file=form.Files.GetFile("Image");if(file is null||file.Length<=0||file.Length>10*1024*1024)return Results.BadRequest("请选择不超过10MB的图片。 ");
                    if(current.Length>=20&&!current.Any(x=>x.ImageKey==intent.OrderId))return Results.BadRequest("最多20张图片，请先整理图片。");
                    using var buffer=new MemoryStream();await file.CopyToAsync(buffer,http.RequestAborted);await client.UploadGalleryAsync(scope.ShopId,product.Id,intent.OrderId,buffer.ToArray(),file.ContentType);
                }else{
                    var original=intent.Lines?.SingleOrDefault()?.AttributeValueIds??[];
                    if(!current.Select(x=>x.ImageKey).SequenceEqual(original)||current.FirstOrDefault(x=>x.IsPrimary)?.ImageKey!=intent.OrderId)return Results.Conflict("商品图片已变化，请刷新后重新整理。");
                    if(!Guid.TryParse(form["Primary"],out var primary))return Results.BadRequest("请选择主图。");
                    var removed=new HashSet<Guid>();foreach(var value in form["Remove"]){if(!Guid.TryParse(value,out var key)||!original.Contains(key))return Results.BadRequest("待移除图片无效。");removed.Add(key);}
                    var sorted=original.Where(k=>!removed.Contains(k)).Select(k=>(Key:k,Order:int.TryParse(form["Order."+k],out var order)?order:int.MaxValue)).OrderBy(x=>x.Order).Select(x=>x.Key).ToArray();
                    if(sorted.Length>0&&!sorted.Contains(primary))return Results.BadRequest("主图不能同时移除，请重新选择主图。");
                    await client.GallerySelectionAsync(scope.ShopId,product.Id,new(sorted,sorted.Length==0?Guid.Empty:primary,removed.ToArray()));
                }
                return Results.LocalRedirect("/operations/products?product="+product.Id);
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请刷新后整理图片。");}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(e is HttpRequestException or TaskCanceledException){return Results.Problem("图片保存结果尚未确认，请返回查询最新图片。",statusCode:503);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(11*1024*1024));
        app.MapGet("/operations/media/product/{product:int}/image",async(int product,HttpContext http,WebWorkspaceContext workspace,WebStoreContext context,WebStoreClient client)=>{
            http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            try{var scope=await Owner(workspace,context);var image=await client.OperationImageAsync(scope.ShopId,product);return Results.Bytes(image.Bytes,image.Mime);}
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
        }).RequireAuthorization();
        app.MapGet("/operations/media/storefront/{key:guid}/image",async(Guid key,HttpContext http,WebWorkspaceContext workspace,WebStoreContext context,WebStoreClient client)=>{
            http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            try{var scope=await Owner(workspace,context);var image=await client.StorefrontImageAsync(scope.ShopId,key);return Results.Bytes(image.Bytes,image.Mime);}
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
        }).RequireAuthorization();
        app.MapPost("/operations/media/upload",async(HttpContext http,IAntiforgery anti,WebWorkspaceContext workspace,WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>{
            try{
                await anti.ValidateRequestAsync(http);var scope=await Owner(workspace,context);var form=await http.Request.ReadFormAsync();var kind=form["Kind"].ToString();
                if(kind is not("product" or "logo" or "leaflet"))return Results.BadRequest();
                var intent=forms.Read(form["Token"],scope,"media-"+kind);var file=form.Files.GetFile("Image");var limit=kind=="product"?4*1024*1024:2*1024*1024;
                if(file is null||file.Length<=0||file.Length>limit)return Results.BadRequest($"请选择不超过{limit/1024/1024}MB的静态图片。");
                using var buffer=new MemoryStream();await file.CopyToAsync(buffer,http.RequestAborted);var bytes=buffer.ToArray();
                if(kind=="product"){
                    var product=await client.OperationProductAsync(scope.ShopId,intent.ProductId);
                    if(product.ProductKey!=intent.ProductKey)return Results.Conflict("商品已变化，请重新打开页面。");
                    await client.UploadProductImageAsync(scope.ShopId,product.Id,bytes,file.ContentType);
                }else{
                    var current=await client.StorefrontAsync(scope.ShopId);
                    if(current.Revision!=intent.OrderId)return Results.Conflict("装修图片已变化，请刷新核对。");
                    await client.SaveStorefrontAsync(scope.ShopId,new(current.Revision,current.Announcement,current.ThemeColor,current.Featured.Select(p=>p.Id).ToArray(),current.LogoKey,current.CoverKey,kind=="logo"?bytes:null,kind=="leaflet"?bytes:null));
                }
                return Results.LocalRedirect(WebDesignScene.Location(kind,intent.ProductId));
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请刷新后再上传。");}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(e is HttpRequestException or TaskCanceledException){return Results.Problem("保存结果尚未确认，请刷新核对。",statusCode:503);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(5*1024*1024));
    }
    private static async Task<WebStoreScope> Owner(WebWorkspaceContext workspace,WebStoreContext context){
        var state=await workspace.GetAsync();
        if(state.OperationShop is not{CanManage:true,Role:"Owner"} shop)throw new WebWorkspaceException(HttpStatusCode.Forbidden,"仅当前店主可编辑本店图片。");
        return new(context.Account().Subject,shop.Id,shop.Name);
    }
}
