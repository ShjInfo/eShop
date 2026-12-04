using System.Net;
using System.Net.Http.Json;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Dapper;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.TestHost;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task ListingLibraryPreservesPinnedDraftsAfterScopedPublication() => WithShopsAsync(async fixture =>
    {
        const string library="/api/platform/listing-library";
        const string shop="/api/hosted-shops/1/api/listing-templates";
        const string other="/api/hosted-shops/2/api/listing-templates";
        await using var host=await OpenHostedAsync(fixture);
        using var api=host.GetTestClient();
        await using var platform=new NpgsqlConnection(fixture.Platform);
        await platform.OpenAsync(Ct);
        Assert.AreEqual(48,await platform.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ListingLibraryCategory"));
        Assert.AreEqual(11,await platform.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ListingLibraryImage"));
        var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(HostPath("PlatformAdmin.API"));
        var seedPhotos=await platform.QueryAsync<(string Url,string Digest)>("SELECT LegacyUrl,Digest FROM dbo.ListingLibraryImage");
        foreach(var (url,digest) in seedPhotos)
        {
            await using var seed=assembly.GetManifestResourceStream("ListingSamples."+Path.GetFileName(url))!;
            Assert.AreEqual(digest,Convert.ToHexString(await SHA256.HashDataAsync(seed,Ct)));
        }
        await SeedListingLibraryAsync(platform);
        Assert.AreEqual(66,await platform.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ListingLibraryVersion"));
        await Expect(HttpMethod.Get,library,Owner,HttpStatusCode.Forbidden);

        var original=(await Read<ListingLibraryVersion[]>(HttpMethod.Get,library,Admin)).Single(item=>item.Template.Code=="G08");
        var oldKey=Guid.NewGuid();
        var oldPath=$"{shop}/drafts/{oldKey:D}";
        await Read<ListingEditDraft>(HttpMethod.Put,oldPath,Owner,
            new SaveListingEditDraft("G08",1,"番茄炒蛋旧草稿",new(){{"dish_portion","300克"}},0));
        var galleryPath=$"{shop}/galleries/draft/{oldKey:D}";
        var oldSample=(await Read<ListingGallery>(HttpMethod.Get,galleryPath,Owner)).Samples.Single();
        var oldGallery=await Read<ListingGallery>(HttpMethod.Post,$"{galleryPath}/samples/{oldSample.ImageKey:D}?revision=0",Owner);
        await Expect(HttpMethod.Post,library+"/copy",Owner,HttpStatusCode.Forbidden,new ListingLibraryCopy("G08",1,null));
        var copy=await Read<ListingLibraryVersion>(HttpMethod.Post,library+"/copy",Admin,new ListingLibraryCopy("G08",1,null));
        Assert.AreEqual(2,copy.Template.Version);
        var path=$"{library}/G08/2";
        var fields=copy.Template.Fields.Select(f=>f.Key=="dish_portion"?f with { Label="每盘净份量" }:f).ToArray();
        var badFields=fields.Select(f=>f.Key=="price"?f with { Kind="text" }:f).ToArray();
        await Expect(HttpMethod.Put,path,Admin,HttpStatusCode.BadRequest,new ListingLibraryEdit(copy.Revision,"番茄炒蛋新版","番茄炒蛋新版",badFields));
        var edited=await Read<ListingLibraryVersion>(HttpMethod.Put,path,Admin,new ListingLibraryEdit(copy.Revision,"单点热菜新版","番茄炒蛋新版",fields));
        Assert.AreNotEqual(original.ContentDigest,edited.ContentDigest);
        await Expect(HttpMethod.Put,path,Admin,HttpStatusCode.Conflict,new ListingLibraryEdit(copy.Revision,"旧窗口","旧窗口",fields));
        byte[] photo;
        using(var originalImage=await SendAsync(api,HttpMethod.Get,$"{galleryPath}/samples/{oldSample.ImageKey:D}",Owner))
        {
            Assert.AreEqual(HttpStatusCode.OK,originalImage.StatusCode);
            photo=await originalImage.Content.ReadAsByteArrayAsync(Ct);
        }
        using(var upload=new HttpRequestMessage(HttpMethod.Post,$"{path}/images?revision={edited.Revision}&name={Uri.EscapeDataString("新版例图")}"){Content=new ByteArrayContent(photo)})
        {
            upload.Headers.Add("X-Test-Person",Admin.ToString());
            upload.Headers.Authorization=new("Bearer","active");
            using var result=await api.SendAsync(upload,Ct);
            Assert.AreEqual(HttpStatusCode.OK,result.StatusCode,await result.Content.ReadAsStringAsync(Ct));
            edited=(await result.Content.ReadFromJsonAsync<ListingLibraryVersion>(Ct))!;
        }
        var sample=edited.Samples[1];
        Assert.AreNotEqual(oldSample.ImageKey,sample.ImageKey);
        edited=await Read<ListingLibraryVersion>(HttpMethod.Post,$"{path}/images/{sample.ImageKey:D}/cover?revision={edited.Revision}",Admin);
        Assert.AreEqual(sample.ImageKey,edited.Samples[0].ImageKey);
        edited=await Read<ListingLibraryVersion>(HttpMethod.Delete,$"{path}/images/{oldSample.ImageKey:D}?revision={edited.Revision}",Admin);
        await Expect(HttpMethod.Get,$"{path}/images/{sample.ImageKey:D}",Owner,HttpStatusCode.Forbidden);
        await Expect(HttpMethod.Get,$"{shop}/galleries/template/G08/samples/{sample.ImageKey:D}",Owner,HttpStatusCode.NotFound);
        await Expect(HttpMethod.Post,path+"/state",Admin,HttpStatusCode.Conflict,new ListingLibraryChange(edited.Revision,"publish","跳过送审",[]));
        var review=await Read<ListingLibraryVersion>(HttpMethod.Post,path+"/state",Admin,new ListingLibraryChange(edited.Revision,"submit","送审新版",[]));
        var live=await Read<ListingLibraryVersion>(HttpMethod.Post,path+"/state",Admin,new ListingLibraryChange(review.Revision,"publish","仅隔离店铺开放",[1]));
        Assert.AreEqual(2,(await Read<ListingEditTemplate[]>(HttpMethod.Get,shop,Owner)).Single(t=>t.Code=="G08").Version);
        Assert.AreEqual(1,(await Read<ListingEditTemplate[]>(HttpMethod.Get,other,OtherOwner)).Single(t=>t.Code=="G08").Version);
        await Expect(HttpMethod.Get,$"{other}/galleries/template/G08/samples/{sample.ImageKey:D}",OtherOwner,HttpStatusCode.NotFound);
        var activeGallery=await Read<ListingGallery>(HttpMethod.Get,shop+"/galleries/template/G08",Owner);
        Assert.IsTrue(activeGallery.Samples.Single().PreviewUrl.EndsWith($"/{sample.ImageKey:D}",StringComparison.Ordinal));

        var newKey=Guid.NewGuid();
        var draftPath=$"{shop}/drafts/{newKey:D}";
        var first=await Read<ListingEditDraft>(HttpMethod.Put,draftPath,Owner,
            new SaveListingEditDraft("G08",2,"番茄炒蛋新版草稿",new(){{"dish_portion","250克"}},0));
        var newGalleryPath=$"{shop}/galleries/draft/{newKey:D}";
        await Read<ListingGallery>(HttpMethod.Post,$"{newGalleryPath}/samples/{sample.ImageKey:D}?revision=0",Owner);
        await Read<ListingLibraryVersion>(HttpMethod.Post,path+"/state",Admin,new ListingLibraryChange(live.Revision,"retire","隔离停用复核",null));
        Assert.AreEqual(1,(await Read<ListingEditTemplate[]>(HttpMethod.Get,shop,Owner)).Single(t=>t.Code=="G08").Version);
        await Expect(HttpMethod.Put,$"{shop}/drafts/{Guid.NewGuid():D}",Owner,HttpStatusCode.Conflict,new SaveListingEditDraft("G08",2,"不得新选停用版本",[],0));
        Assert.AreEqual("每盘净份量",(await Read<ListingEditDraft>(HttpMethod.Get,draftPath,Owner)).Template!.Fields.Single(f=>f.Key=="dish_portion").Label);
        await Read<ListingEditDraft>(HttpMethod.Put,draftPath,Owner,new SaveListingEditDraft("G08",2,"继续编辑历史草稿",new(){{"dish_portion","250克"}},first.Revision));
        Assert.AreEqual(sample.ImageKey,(await Read<ListingGallery>(HttpMethod.Get,newGalleryPath,Owner)).Images.Single().ImageKey);
        Assert.AreEqual(oldGallery.Images.Single(),(await Read<ListingGallery>(HttpMethod.Get,galleryPath,Owner)).Images.Single());
        Assert.AreEqual(8,await platform.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ListingLibraryAudit WHERE Code='G08' AND Version=2 AND Actor=@Admin",new { Admin }));

        await using var db=new NpgsqlConnection(fixture.FirstShop);
        var legacy=Guid.NewGuid();
        await db.ExecuteAsync("""
            INSERT INTO dbo.ShopListingDraft(DraftKey,TemplateCode,TemplateVersion,Title,FieldValues)
            VALUES(@legacy,'S02',1,'旧版保洁',CAST(@fields AS jsonb))
            """,new { legacy, fields="{\"scope\":\"历史清单\"}" });
        var legacyDraft=await Read<ListingEditDraft>(HttpMethod.Get,$"{shop}/drafts/{legacy:D}",Owner);
        Assert.AreEqual(1,legacyDraft.Template!.Version);
        Assert.IsFalse(legacyDraft.Template.Fields.Any(f=>f.Key=="extra_unit"));
        var variant=await Read<ListingLibraryVersion>(HttpMethod.Post,library+"/copy",Admin,new ListingLibraryCopy("S25",2,"S25-AUDIO"));
        Assert.IsTrue(variant.Template.DraftOnly);
        Assert.IsNotNull(variant.Template.Agreement);
        await Expect(HttpMethod.Get,$"{shop}/galleries/template/S25-AUDIO",Owner,HttpStatusCode.NotFound);
        TestContext.WriteLine($"G08 legacy {oldKey:D}, replacement {newKey:D}; approved cover {sample.ImageKey:D}");

        async Task<T> Read<T>(HttpMethod method,string url,Guid actor,object? body=null)
        {
            using var response=await SendAsync(api,method,url,actor,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
        async Task Expect(HttpMethod method,string url,Guid actor,HttpStatusCode expected,object? body=null)
        {
            using var response=await SendAsync(api,method,url,actor,body);
            Assert.AreEqual(expected,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
        }
    },reuseConnections:true);
}
