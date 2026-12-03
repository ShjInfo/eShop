using System.Net;
using System.Net.Http.Json;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task ListingGalleryAndServiceAgreementAreCopiedIndependentlyAndRemainPrivate() => WithShopsAsync(async fixture =>
    {
        const string root="/api/hosted-shops/1/api/listing-templates";
        const string gallery=root+"/galleries/template/S11";
        const string agreement=root+"/service-agreements/template/S11";
        await using var host=await OpenHostedAsync(fixture);
        using var api=host.GetTestClient();
        var original=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+pX8sAAAAASUVORK5CYII=");
        var first=Guid.NewGuid();
        var second=Guid.NewGuid();

        var initial=await Read<ListingGallery>(HttpMethod.Get,gallery);
        Assert.AreEqual(0L,initial.Revision);
        Assert.IsEmpty(initial.Images);
        using(var invalid=await Upload(gallery,first,0,[60,115,118,103]))
            Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
        using(var outsider=await SendAsync(api,HttpMethod.Get,gallery,OtherOwner))
            Assert.AreEqual(HttpStatusCode.Forbidden,outsider.StatusCode);

        Assert.AreEqual(1L,(await Add(first,0)).Revision);
        Assert.AreEqual(1L,(await Add(first,0)).Revision);
        var uploaded=await Add(second,1);
        Assert.HasCount(2,uploaded.Images);
        Assert.IsTrue(uploaded.Images[0].IsPrimary);
        var arranged=await Read<ListingGallery>(HttpMethod.Put,gallery,new SaveListingGallery(2,[second,first],first));
        CollectionAssert.AreEqual(new[]{second,first},arranged.Images.Select(i=>i.ImageKey).ToArray());
        Assert.AreEqual(first,arranged.Images.Single(i=>i.IsPrimary).ImageKey);
        using(var stale=await SendAsync(api,HttpMethod.Put,gallery,Owner,new SaveListingGallery(2,[first],first)))
            Assert.AreEqual(HttpStatusCode.Conflict,stale.StatusCode);
        using(var wrongClass=await SendAsync(api,HttpMethod.Get,$"{root}/galleries/template/S10/{first}",Owner))
            Assert.AreEqual(HttpStatusCode.NotFound,wrongClass.StatusCode);

        var defaultAgreement=await Read<ListingServiceAgreement>(HttpMethod.Get,agreement);
        Assert.Contains("授权撤回后的通知方式",defaultAgreement.Body);
        Assert.Contains("补充条款",defaultAgreement.Title);
        var baseAgreement=await Read<ListingServiceAgreement>(HttpMethod.Put,agreement,
            new SaveListingServiceAgreement("引荐服务协议","限定仓库范围。\n服务费及成交条件分开约定。",0));
        Assert.AreEqual(1L,baseAgreement.Revision);
        using(var goods=await SendAsync(api,HttpMethod.Get,$"{root}/service-agreements/template/G01",Owner))
            Assert.AreEqual(HttpStatusCode.NotFound,goods.StatusCode);

        var draft=Guid.NewGuid();
        var templates=await Read<ListingEditTemplate[]>(HttpMethod.Get,root);
        await Read<ListingEditDraft>(HttpMethod.Put,$"{root}/drafts/{draft:D}",new SaveListingEditDraft("S11",templates.Single(t=>t.Code=="S11").Version,"仓库引荐",[ ],0));
        var draftGallery=$"{root}/galleries/draft/{draft:D}";
        var draftAgreement=$"{root}/service-agreements/draft/{draft:D}";
        var inherited=await Read<ListingGallery>(HttpMethod.Get,draftGallery);
        CollectionAssert.AreEqual(arranged.Images,inherited.Images);
        Assert.AreEqual(baseAgreement.Body,(await Read<ListingServiceAgreement>(HttpMethod.Get,draftAgreement)).Body);
        await Read<ListingServiceAgreement>(HttpMethod.Put,agreement,new SaveListingServiceAgreement("新版引荐服务协议","修改模板交付约定。",1));
        Assert.AreEqual(baseAgreement.Body,(await Read<ListingServiceAgreement>(HttpMethod.Get,draftAgreement)).Body);
        var edited=await Read<ListingServiceAgreement>(HttpMethod.Put,draftAgreement,
            new SaveListingServiceAgreement("本单引荐服务协议","范围限本单标的。",1));
        Assert.AreEqual(2L,edited.Revision);
        Assert.AreEqual("修改模板交付约定。",(await Read<ListingServiceAgreement>(HttpMethod.Get,agreement)).Body);
        using(var stale=await SendAsync(api,HttpMethod.Put,draftAgreement,Owner,new SaveListingServiceAgreement("旧窗口","待拒绝",1)))
            Assert.AreEqual(HttpStatusCode.Conflict,stale.StatusCode);

        await Read<ListingGallery>(HttpMethod.Put,gallery,new SaveListingGallery(arranged.Revision,[second],second));
        var unchanged=await Read<ListingGallery>(HttpMethod.Get,draftGallery);
        CollectionAssert.AreEqual(arranged.Images,unchanged.Images);
        using(var copy=await SendAsync(api,HttpMethod.Get,$"{draftGallery}/{first}",Owner))
        {
            Assert.AreEqual(HttpStatusCode.OK,copy.StatusCode);
            Assert.AreEqual("image/png",copy.Content.Headers.ContentType?.MediaType);
            CollectionAssert.AreEqual(original,await copy.Content.ReadAsByteArrayAsync(Ct));
        }
        using(var crossShop=await SendAsync(api,HttpMethod.Get,$"{draftGallery.Replace("shops/1","shops/2",StringComparison.Ordinal)}/{first}",OtherOwner))
            Assert.AreEqual(HttpStatusCode.NotFound,crossShop.StatusCode);
        await Read<ListingGallery>(HttpMethod.Put,draftGallery,new SaveListingGallery(inherited.Revision,[],null));
        using(var detached=await SendAsync(api,HttpMethod.Get,$"{draftGallery}/{first}",Owner))
            Assert.AreEqual(HttpStatusCode.NotFound,detached.StatusCode);
        Assert.HasCount(1,(await Read<ListingGallery>(HttpMethod.Get,gallery)).Images);

        async Task<HttpResponseMessage> Upload(string target,Guid key,long revision,byte[] bytes)
        {
            using var request=new HttpRequestMessage(HttpMethod.Put,$"{target}/{key}?revision={revision}"){Content=new ByteArrayContent(bytes)};
            request.Headers.Add("X-Test-Person",Owner.ToString());
            request.Headers.Authorization=new("Bearer","active");
            return await api.SendAsync(request,Ct);
        }
        async Task<ListingGallery> Add(Guid key,long version)
        {
            using var response=await Upload(gallery,key,version,original);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<ListingGallery>(Ct))!;
        }
        async Task<T> Read<T>(HttpMethod method,string url,object? body=null)
        {
            using var response=await SendAsync(api,method,url,Owner,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });
}
