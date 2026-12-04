using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task ShopOwnersCanChooseAllListingTemplatesAndKeepDraftsIndependent() => WithShopsAsync(async fixture =>
    {
        const string root="/api/hosted-shops/1/api/listing-templates";
        await using var host=await OpenHostedAsync(fixture);
        using var api=host.GetTestClient();
        await using var db=new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        var counts=await ReadCounts();
        using(var unauthorized=await SendAsync(api,HttpMethod.Get,root,OtherOwner))
            Assert.AreEqual(HttpStatusCode.Forbidden,unauthorized.StatusCode);
        var templates=await Read<ListingEditTemplate[]>(HttpMethod.Get,root,Owner);
        var codes=new[]{("G",11),("D",4),("S",32),("I",6)}.SelectMany(g=>Enumerable.Range(1,g.Item2).Select(i=>$"{g.Item1}{i:00}")).ToArray();
        CollectionAssert.AreEquivalent(codes,templates.Select(t=>t.Code).ToArray());
        CollectionAssert.AreEquivalent(codes.Where(code=>code[0]=='S'&&string.CompareOrdinal(code,"S19")>=0 ||
                                                        code[0]=='G'&&string.CompareOrdinal(code,"G08")>=0).ToArray(),
            templates.Where(t=>t.DraftOnly).Select(t=>t.Code).ToArray());
        Assert.HasCount(6,templates.Select(t=>t.Group).Distinct().ToArray());
        foreach(var template in templates)
        {
            Assert.AreEqual(template.Fields.Length,template.Fields.Select(f=>f.Key).Distinct(StringComparer.Ordinal).Count(),template.Code);
            if(template.Code.StartsWith('S'))
            {
                var agreement=template.Agreement!;
                var grouped=agreement.ScopeFields.Concat(agreement.PricingFields).Concat(agreement.DeliveryFields)
                    .Concat(agreement.Checkpoints.Select(c=>ListingAgreementLayout.EvidencePrefix+c.Key)).ToArray();
                CollectionAssert.AreEquivalent(template.Fields.Select(f=>f.Key).ToArray(),grouped,template.Code);
            }
            else Assert.IsNull(template.Agreement,template.Code);
            var values=template.Fields.Where(f=>f.Required).ToDictionary(f=>f.Key,Sample,StringComparer.Ordinal);
            var title=$"{template.Name} 草稿";
            var key=Guid.NewGuid();
            var input=new SaveListingEditDraft(template.Code,template.Version,title,values,0);
            var saved=await Read<ListingEditDraft>(HttpMethod.Put,$"{root}/drafts/{key:D}",Owner,input);
            Assert.AreEqual(key,saved.DraftKey);
            Assert.AreEqual(template.Code,saved.TemplateCode);
            Assert.AreEqual(title,saved.Title);
            Assert.AreEqual(1L,saved.Revision);
            Assert.IsEmpty(saved.MissingFields);
            var reopened=await Read<ListingEditDraft>(HttpMethod.Get,$"{root}/drafts/{key:D}",Owner);
            Assert.AreEqual(reopened.Title,saved.Title);
            if(template.DraftOnly&&template.Agreement is not null)
            {
                var agreement=await Read<ListingServiceAgreement>(HttpMethod.Get,$"{root}/service-agreements/draft/{key:D}",Owner);
                Assert.AreEqual(1L,agreement.Revision);
                Assert.Contains(template.Name,agreement.Title);
            }
        }

        var firstPage=await Read<ListingEditDraftPage>(HttpMethod.Get,root+"/drafts?page=1",Owner);
        var secondPage=await Read<ListingEditDraftPage>(HttpMethod.Get,root+"/drafts?page=2",Owner);
        Assert.HasCount(30,firstPage.Items);
        Assert.HasCount(23,secondPage.Items);
        Assert.IsTrue(firstPage.HasMore);
        Assert.IsFalse(secondPage.HasMore);
        Assert.HasCount(53,firstPage.Items.Concat(secondPage.Items).Select(d=>d.DraftKey).Distinct().ToArray());

        var referral=templates.Single(t=>t.Code=="S11");
        Assert.IsTrue(referral.Fields.Any(f=>f.Key=="base_fee")&&referral.Fields.Any(f=>f.Key=="result_fee"));
        var referralKey=Guid.NewGuid();
        var referralPath=$"{root}/drafts/{referralKey:D}";
        var referralInput=new SaveListingEditDraft("S11",referral.Version,"仓库引荐草稿",new(){{"base_fee","100"},{"result_fee","900"}},0);
        var draft=await Read<ListingEditDraft>(HttpMethod.Put,referralPath,Owner,referralInput);
        Assert.AreEqual("100.00",draft.Fields["base_fee"]);
        Assert.AreEqual("900.00",draft.Fields["result_fee"]);
        Assert.Contains("引荐授权凭据索引",draft.MissingFields);
        Assert.AreEqual(1L,(await Read<ListingEditDraft>(HttpMethod.Put,referralPath,Owner,referralInput)).Revision);
        var change=referralInput with{Revision=1,Title="修改后仓库引荐草稿"};
        Assert.AreEqual(2L,(await Read<ListingEditDraft>(HttpMethod.Put,referralPath,Owner,change)).Revision);
        await Expect(HttpMethod.Put,referralPath,Owner,HttpStatusCode.Conflict,change with{Title="尝试旧窗口覆盖"});
        await Expect(HttpMethod.Put,referralPath,Owner,HttpStatusCode.Conflict,change with{Revision=2,TemplateCode="I01",Fields=new()});
        await Expect(HttpMethod.Put,referralPath,Owner,HttpStatusCode.Conflict,change with{Revision=2,TemplateVersion=0});
        await Expect(HttpMethod.Put,referralPath,OtherOwner,HttpStatusCode.Forbidden,change);
        await Expect(HttpMethod.Get,referralPath.Replace("shops/1","shops/2",StringComparison.Ordinal),OtherOwner,HttpStatusCode.NotFound);
        Assert.IsEmpty((await Read<ListingEditDraftPage>(HttpMethod.Get,root.Replace("shops/1","shops/2",StringComparison.Ordinal)+"/drafts",OtherOwner)).Items);

        var informationPath=$"{root}/drafts/{Guid.NewGuid():D}";
        await Expect(HttpMethod.Put,informationPath,Owner,HttpStatusCode.BadRequest,
            new SaveListingEditDraft("I01",1,"出租信息",new(){{"price","200"}},0));
        var eventVersion=templates.Single(t=>t.Code=="S13").Version;
        await Expect(HttpMethod.Put,informationPath,Owner,HttpStatusCode.BadRequest,
            new SaveListingEditDraft("S13",eventVersion,"烘焙课",new(){{"seat_price","0"}},0));
        await Expect(HttpMethod.Put,informationPath,Owner,HttpStatusCode.BadRequest,
            new SaveListingEditDraft("S11",referral.Version,"仓库引荐",new(){{"result_fee","0"}},0));
        await Expect(HttpMethod.Put,informationPath,Owner,HttpStatusCode.BadRequest,
            referralInput with{Fields=new(){{"evidence_deal","仅提交意向书"}}});
        await Expect(HttpMethod.Put,informationPath,Owner,HttpStatusCode.Conflict,referralInput with{TemplateVersion=1});
        var crew=templates.Single(t=>t.Code=="S05");
        var crewFields=crew.Fields.ToDictionary(f=>f.Key,StringComparer.Ordinal);
        var crewSaved=await Read<ListingEditDraft>(HttpMethod.Put,$"{root}/drafts/{Guid.NewGuid():D}",Owner,
            new SaveListingEditDraft("S05",crew.Version,"双人卸货",new()
            {
                ["workers"]="2",["max_hours"]="8",["hour_fee"]="50",
                ["evidence_start"]=crewFields["evidence_start"].Options![1],
                ["evidence_finish"]=crewFields["evidence_finish"].Options![2]
            },0));
        Assert.Contains("现场图片",crewSaved.Fields["evidence_start"]);
        Assert.Contains("双方签字凭证",crewSaved.Fields["evidence_finish"]);
        Assert.AreEqual("50.00",crewSaved.Fields["hour_fee"]);
        Assert.Contains("平台独立复核",draft.Fields["evidence_deal"]);
        await Expect(HttpMethod.Put,informationPath,Owner,HttpStatusCode.BadRequest,
            new SaveListingEditDraft("D01",1,"表格下载",new(){{"price","0"}},0));
        await Expect(HttpMethod.Put,informationPath,Owner,HttpStatusCode.BadRequest,
            new SaveListingEditDraft("G08",1,"番茄炒蛋",new(){{"price","0"}},0));
        await Expect(HttpMethod.Put,informationPath,Owner,HttpStatusCode.BadRequest,
            new SaveListingEditDraft("G10",1,"红烧牛肉面",new(){{"broth","未定义的出餐方式"}},0));
        await Expect(HttpMethod.Put,informationPath,Owner,HttpStatusCode.BadRequest,
            new SaveListingEditDraft("G11",1,"猪肉白菜水饺",new(){{"pieces_per_portion","0"}},0));
        var recycling=await Read<ListingEditDraft>(HttpMethod.Put,informationPath,Owner,
            new SaveListingEditDraft("I06",1,"回收信息",new(){{"role","回收方"}},0));
        Assert.Contains("回收方授权凭据索引",recycling.MissingFields);
        Assert.AreEqual(counts,await ReadCounts());
        Assert.AreEqual(templates.Length+3,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopListingDraft"));
        TestContext.WriteLine($"LISTING_TEMPLATES\t{templates.Length}\t{referralKey}\t{recycling.DraftKey}");

        Task<(int Products,int Orders)> ReadCounts()=>db.QuerySingleAsync<(int Products,int Orders)>("""
            SELECT (SELECT count(*)::int FROM dbo.Product) AS Products,(SELECT count(*)::int FROM dbo.ShopOrder) AS Orders
            """);

        async Task<T> Read<T>(HttpMethod method,string path,Guid actor,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }

        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode code,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(code,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
        }
    },reuseConnections:true);

    private static string Sample(ListingEditField field)=>field.Kind switch
    {
        "integer"=>"2",
        "money"=>"30.00",
        "date"=>"2026-12-20",
        "choice"=>field.Options![0],
        _=>"隔离模板验收"
    };
}
