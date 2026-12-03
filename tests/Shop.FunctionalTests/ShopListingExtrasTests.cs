using System.Net;
using System.Net.Http.Json;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task ListingSamplesAreOptInAndStayScopedToTheirTemplateAndShop() => WithShopsAsync(async fixture =>
    {
        const string root="/api/hosted-shops/1/api/listing-templates";
        const string template=root+"/galleries/template/S11";
        await using var host=await OpenHostedAsync(fixture);
        using var api=host.GetTestClient();
        var expected=new Dictionary<string,string>
        {
            ["G08"]="demo-food-hot-dish.jpg",["G09"]="demo-food-rice-set.jpg",
            ["G10"]="demo-food-noodles.jpg",["G11"]="demo-food-snack.jpg",
            ["S04"]="demo-appliance-inspection.png",["S05"]="demo-temporary-loading.png",["S07"]="demo-consultation-online.png",
            ["S11"]="demo-housing-referral.png",["S13"]="demo-adult-photography-course.png",["S17"]="demo-wedding-photography.png",
            ["S25"]="demo-rental-audio-kit.jpg"
        };
        foreach(var (code,file) in expected)
        {
            var path=$"{root}/galleries/template/{code}";
            var gallery=await Read<ListingGallery>(HttpMethod.Get,path);
            Assert.IsEmpty(gallery.Images);
            var sample=gallery.Samples.Single();
            Assert.AreEqual("/images/"+file,sample.PreviewUrl);
            using var preview=await SendAsync(api,HttpMethod.Get,$"{path}/samples/{sample.ImageKey:D}",Owner);
            Assert.AreEqual(HttpStatusCode.OK,preview.StatusCode);
            Assert.IsEmpty((await Read<ListingGallery>(HttpMethod.Get,path)).Images);
            var added=await Read<ListingGallery>(HttpMethod.Post,$"{path}/samples/{sample.ImageKey:D}?revision=0");
            Assert.AreEqual(sample.ImageKey,added.Images.Single().ImageKey);
            Assert.IsTrue(added.Images.Single().IsPrimary);
            using var photo=await SendAsync(api,HttpMethod.Get,$"{path}/{sample.ImageKey:D}",Owner);
            Assert.AreEqual(HttpStatusCode.OK,photo.StatusCode);
            Assert.AreEqual(file.EndsWith(".jpg",StringComparison.Ordinal)?"image/jpeg":"image/png",photo.Content.Headers.ContentType?.MediaType);
            var stored=await photo.Content.ReadAsByteArrayAsync(Ct);
            Assert.IsGreaterThan(1000,stored.Length);
            CollectionAssert.AreEqual(stored,await preview.Content.ReadAsByteArrayAsync(Ct));
        }

        var saved=await Read<ListingGallery>(HttpMethod.Get,template);
        var selected=saved.Samples.Single().ImageKey;
        using(var crossTemplate=await SendAsync(api,HttpMethod.Get,$"{root}/galleries/template/G01/samples/{selected:D}",Owner))
            Assert.AreEqual(HttpStatusCode.NotFound,crossTemplate.StatusCode);
        using(var otherOwner=await SendAsync(api,HttpMethod.Get,$"{template}/samples/{selected:D}",OtherOwner))
            Assert.AreEqual(HttpStatusCode.Forbidden,otherOwner.StatusCode);
        var replay=await Read<ListingGallery>(HttpMethod.Post,$"{template}/samples/{selected:D}?revision=0");
        Assert.AreEqual(saved.Revision,replay.Revision);
        Assert.HasCount(1,replay.Images);
        using(var otherClass=await SendAsync(api,HttpMethod.Post,$"{root}/galleries/template/G01/samples/{selected:D}?revision=0",Owner))
            Assert.AreEqual(HttpStatusCode.NotFound,otherClass.StatusCode);
        using(var otherShop=await SendAsync(api,HttpMethod.Post,$"{template}/samples/{selected:D}?revision=1",OtherOwner))
            Assert.AreEqual(HttpStatusCode.Forbidden,otherShop.StatusCode);

        var draftKey=Guid.NewGuid();
        var version=(await Read<ListingEditTemplate[]>(HttpMethod.Get,root)).Single(t=>t.Code=="S11").Version;
        await Read<ListingEditDraft>(HttpMethod.Put,$"{root}/drafts/{draftKey:D}",new SaveListingEditDraft("S11",version,"住宅租房引荐",[],0));
        var draftPath=$"{root}/galleries/draft/{draftKey:D}";
        var draft=await Read<ListingGallery>(HttpMethod.Get,draftPath);
        Assert.AreEqual(selected,draft.Samples.Single().ImageKey);
        Assert.AreEqual(selected,draft.Images.Single().ImageKey);
        await Read<ListingGallery>(HttpMethod.Put,template,new SaveListingGallery(saved.Revision,[],null));
        using(var stale=await SendAsync(api,HttpMethod.Post,$"{template}/samples/{selected:D}?revision=1",Owner))
            Assert.AreEqual(HttpStatusCode.Conflict,stale.StatusCode);
        var restored=await Read<ListingGallery>(HttpMethod.Post,$"{template}/samples/{selected:D}?revision=2");
        Assert.AreEqual(selected,restored.Images.Single().ImageKey);
        await Read<ListingGallery>(HttpMethod.Put,draftPath,new SaveListingGallery(draft.Revision,[],null));
        var draftSelection=await Read<ListingGallery>(HttpMethod.Post,$"{draftPath}/samples/{selected:D}?revision=2");
        Assert.AreEqual(selected,draftSelection.Images.Single().ImageKey);
        Assert.AreEqual(restored.Revision,(await Read<ListingGallery>(HttpMethod.Get,template)).Revision);

        var ownImage=Guid.NewGuid();
        var pixels=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+pX8sAAAAASUVORK5CYII=");
        using var upload=new HttpRequestMessage(HttpMethod.Put,$"{template}/{ownImage:D}?revision={restored.Revision}")
            {Content=new ByteArrayContent(pixels)};
        upload.Headers.Add("X-Test-Person",Owner.ToString());
        upload.Headers.Authorization=new("Bearer","active");
        using var uploaded=await api.SendAsync(upload,Ct);
        Assert.AreEqual(HttpStatusCode.OK,uploaded.StatusCode);
        var ownGallery=await Read<ListingGallery>(HttpMethod.Put,template,new SaveListingGallery(restored.Revision+1,[ownImage],ownImage));
        var withSample=await Read<ListingGallery>(HttpMethod.Post,$"{template}/samples/{selected:D}?revision={ownGallery.Revision}");
        Assert.AreEqual(ownImage,withSample.Images.Single(image=>image.IsPrimary).ImageKey);

        async Task<T> Read<T>(HttpMethod method,string url,object? body=null)
        {
            using var response=await SendAsync(api,method,url,Owner,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });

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
