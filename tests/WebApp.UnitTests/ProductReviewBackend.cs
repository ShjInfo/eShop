using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using eShop.StoreCommerce;

namespace eShop.WebApp.UnitTests;
public sealed partial class CommerceBackend
{
    public bool ProductCommentsEnabled{get;set;}=true;
    public bool ProductRatingsEnabled{get;set;}=true;
    public Dictionary<(string Subject,int Shop),StoreReviewInput> ProductReviewWrites{get;}=[];
    private async Task<HttpResponseMessage?> RespondProductReviewsAsync(HttpRequestMessage request)
    {
        var path=request.RequestUri!.AbsolutePath;
        var match=Regex.Match(path,@"^/api/(?:hosted-shops/(10|20)/commerce/products/7|public/mall/shops/(10|20)/products/7)/reviews$");
        if(!match.Success)return null;
        var shop=int.Parse(match.Groups[1].Success?match.Groups[1].Value:match.Groups[2].Value);
        var subject=request.Headers.Authorization?.Parameter??"";
        var anonymous=path.Contains("/public/");
        if(request.Method==HttpMethod.Put){
            if(anonymous||subject.Length==0)return new(HttpStatusCode.Unauthorized);
            var input=(await request.Content!.ReadFromJsonAsync<StoreReviewInput>())!;
            if(!ProductCommentsEnabled||input.Rating.HasValue&&!ProductRatingsEnabled)return new(HttpStatusCode.Conflict);
            if(input.Rating is <1 or >5||input.Comment?.Length>2000||string.IsNullOrWhiteSpace(input.Comment)&&input.Rating is null)return new(HttpStatusCode.BadRequest);
            ProductReviewWrites[(subject,shop)]=input;
            return Json(new StoreProductReview(7,"本店商品",input.Comment??"",input.Rating,DateTime.UtcNow));
        }
        ProductReviewWrites.TryGetValue((subject,shop),out var own);
        var rows=ProductReviewWrites.Where(p=>p.Key.Shop==shop).Select(p=>new StoreProductReview(7,"本店商品",p.Value.Comment??"",p.Value.Rating,DateTime.UtcNow,Guid.NewGuid(),"谢谢反馈")).ToArray();
        return Json(new StoreReviewPage(rows,false){AllowsComments=ProductCommentsEnabled,AllowsRatings=ProductCommentsEnabled&&ProductRatingsEnabled,OwnReview=anonymous?null:own,TotalCount=rows.Length,PageIndex=0,TotalPages=rows.Length>0?1:0});
    }
}
