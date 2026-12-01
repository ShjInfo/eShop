using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
using eShop.ShopDesign;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task DesignDraftGenerationIsIdempotentScopedReviewedAndRestorable()=>WithCommerceAsync(async(_,db,id,baseConfig)=>{
        var ct=CancellationToken.None;await using var app=await TestAppAsync(selfHostingSettings:baseConfig.AsEnumerable());
        var runtime=app.Services.GetRequiredService<HostedShopRuntime>();var catalog=await runtime.OpenAsync(id,ct);
        var owner=(await Repository.GetShopOwnershipAsync(id,ct)).OwnerPersonGuid!.Value;
        var config=new ConfigurationBuilder().AddConfiguration(baseConfig).AddInMemoryCollection(new Dictionary<string,string?>{
            ["AiDesign:Enabled"]="true",["AiDesign:ApiKey"]="synthetic-key",["AiDesign:Endpoint"]="https://dashscope.aliyuncs.com/compatible-mode/v1/images/generations",["AiDesign:Model"]="qwen-image-3.0",["AiDesign:PriceVersion"]="test-price",["AiDesign:PricePerImage"]="0.1",["AiDesign:DailyBudgetPerShop"]="1"
        }).Build();
        using var pixels=new SKBitmap(64,64);pixels.Erase(SKColors.DarkGreen);using var skImage=SKImage.FromBitmap(pixels);using var png=skImage.Encode(SKEncodedImageFormat.Png,100);var bytes=png.ToArray();
        var model=new DesignModelHandler(bytes);var provider=new ShopDesignProvider(config,new DesignClients(model));var service=new ShopDesignService(config,Repository,runtime,provider);
        Assert.IsTrue(service.Status().Available);
        var request=new ShopDesignRequest(Guid.NewGuid(),"logo",0,"简洁、绿色的店铺标志",true);
        var draft=await service.Queue(id,owner,request,ct);Assert.AreEqual("Queued",draft.State);
        Assert.AreEqual(draft.Id,(await service.Queue(id,owner,request,ct)).Id);Assert.AreEqual(0,model.Calls);
        Assert.AreEqual(403,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.Queue(id,Guid.NewGuid(),request with{RequestId=Guid.NewGuid()},ct))).StatusCode);
        Assert.IsTrue(await service.ProcessOne(ct));Assert.AreEqual(1,model.Calls);
        var prompt=model.Prompts.Single();
        Assert.Contains("原创",prompt);Assert.Contains("8:5",prompt);Assert.Contains("底部40%",prompt);Assert.Contains("审核店铺",prompt);
        Assert.DoesNotContain("[SCOPE]",prompt);Assert.DoesNotContain("ProductKey",prompt);
        var ready=(await service.List(id,ct)).Single(d=>d.Id==draft.Id);Assert.AreEqual("Ready",ready.State);Assert.AreEqual(0.1m,ready.ActualCost);Assert.AreEqual(1,ready.ImageCount);
        await service.Queue(id,owner,request,ct);Assert.IsFalse(await service.ProcessOne(ct));Assert.AreEqual(1,model.Calls);
        var snapshot=await service.ValidatePublish(id,ready,owner,ct);var image=await service.DraftImage(id,draft.Id,ct);Assert.IsNotNull(image);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SetDesignAsync(owner,"logo",0,new(Guid.Empty,draft.Id),image,ct))).StatusCode);
        var published=await catalog.SetDesignAsync(owner,"logo",0,new(Guid.Empty,draft.Id,true,snapshot),image,ct);
        Assert.AreEqual(draft.Id,(await catalog.ReadStorefrontAsync(false,ct)).LogoKey);
        Assert.IsNotNull(await catalog.ReadStorefrontImageAsync(draft.Id,false,ct));
        var repeat=await catalog.SetDesignAsync(owner,"logo",0,new(Guid.Empty,draft.Id,true,snapshot),image,ct);Assert.AreEqual(published.Revision,repeat.Revision);
        Assert.AreEqual(403,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SetDesignAsync(Guid.NewGuid(),"logo",0,new(published.Revision,null,true),null,ct))).StatusCode);
        var cleared=await catalog.SetDesignAsync(owner,"logo",0,new(published.Revision,null,true),null,ct);Assert.IsNull((await catalog.ReadStorefrontAsync(false,ct)).LogoKey);
        Assert.HasCount(1,await catalog.ReadDesignHistoryAsync("logo",0,ct));
        await catalog.SetDesignAsync(owner,"logo",0,new(cleared.Revision,draft.Id,true,snapshot),null,ct);Assert.IsNotNull(await catalog.ReadActiveDesignImageAsync("logo",0,ct));
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET Name='店铺改名'");
        Assert.IsNull(await catalog.ReadActiveDesignImageAsync("logo",0,ct));
        Assert.IsNull((await catalog.ReadStorefrontAsync(false,ct)).LogoKey);
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ValidatePublish(id,ready,owner,ct))).StatusCode);
    });
    [TestMethod]
    public Task ProductDesignUsesRealPhotoAndRejectsChangedFactsBeforePublishing()=>WithCommerceAsync(async(_,db,id,baseConfig)=>{
        var ct=CancellationToken.None;await using var app=await TestAppAsync(selfHostingSettings:baseConfig.AsEnumerable());var runtime=app.Services.GetRequiredService<HostedShopRuntime>();var catalog=await runtime.OpenAsync(id,ct);var owner=(await Repository.GetShopOwnershipAsync(id,ct)).OwnerPersonGuid!.Value;
        var product=await db.ExecuteScalarAsync<int>("SELECT min(Id)::int FROM dbo.Product");
        var config=new ConfigurationBuilder().AddConfiguration(baseConfig).AddInMemoryCollection(new Dictionary<string,string?>{["AiDesign:Enabled"]="true",["AiDesign:ApiKey"]="synthetic-key",["AiDesign:Endpoint"]="https://dashscope.aliyuncs.com/compatible-mode/v1/images/generations",["AiDesign:PricePerImage"]="0.1",["AiDesign:PriceVersion"]="test-price"}).Build();
        using var pixels=new SKBitmap(64,64);pixels.Erase(SKColors.Blue);using var bitmap=SKImage.FromBitmap(pixels);using var png=bitmap.Encode(SKEncodedImageFormat.Png,100);var bytes=png.ToArray();var model=new DesignModelHandler(bytes);var service=new ShopDesignService(config,Repository,runtime,new ShopDesignProvider(config,new DesignClients(model)));
        var input=new ShopDesignRequest(Guid.NewGuid(),"product",product,"保留真实商品，仅换背景",true);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.Queue(id,owner,input,ct))).StatusCode);
        await catalog.SaveImageAsync(product,"catalog",new MemoryStream(bytes),"image/png",ct);
        var queued=await service.Queue(id,owner,input,ct);await service.ProcessOne(ct);Assert.IsTrue(model.UsedReference);
        var ready=(await service.List(id,ct)).Single(d=>d.Id==queued.Id);var snapshot=await service.ValidatePublish(id,ready,owner,ct);
        await db.ExecuteAsync("UPDATE dbo.Product SET Price=Price+1 WHERE Id=@product",new{product});
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ValidatePublish(id,ready,owner,ct))).StatusCode);
        var image=await service.DraftImage(id,ready.Id,ct);
        Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>catalog.SetDesignAsync(owner,"product",product,new(Guid.Empty,ready.Id,true,snapshot),image,ct))).StatusCode);
        Assert.IsNull((await catalog.ReadDesignTargetAsync("product",product,ct)).ImageId);
    });
    private sealed class DesignClients(DesignModelHandler handler):IHttpClientFactory{private readonly HttpClient client=new(handler);public HttpClient CreateClient(string name)=>client;}
    private sealed class DesignModelHandler(byte[] image):HttpMessageHandler{
        internal int Calls;internal List<string> Prompts=[];internal bool UsedReference;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            Calls++;var body=await request.Content!.ReadFromJsonAsync<JsonElement>(ct);Prompts.Add(body.GetProperty("prompt").GetString()!);UsedReference=body.TryGetProperty("image",out _);
            return new(HttpStatusCode.OK){Content=JsonContent.Create(new{data=new[]{new{b64_json=Convert.ToBase64String(image)}},usage=new{output_image_count=1,output_width=64,output_height=64,input_image_count=UsedReference?1:0}})};
        }
    }
}
[TestClass]
public sealed class ShopDesignRuleTests{
    [TestMethod]public void LogoDrawingRequestContainsOnlySceneRulesAndVisualFacts(){
        var snapshot=new ShopDesignSnapshot("山海经信息","CNY",7,Guid.NewGuid(),"不该进入Logo的商品","私有描述",99,true,"{\"invalid\":true}");
        var rules=ShopDesignRules.Read();
        var prompt=ShopDesignImagePrompt.Build(rules,"logo",snapshot,"绿色圆形小店，白色背景");
        Assert.Contains("山海经信息",prompt);Assert.Contains("绿色圆形小店",prompt);Assert.Contains(rules.ImageInstructions["logo"],prompt);
        foreach(var excluded in new[]{"[SCOPE]","[BRAND]","ProductKey","OfferJson","私有描述","不该进入Logo的商品","CNY","99",snapshot.ProductKey.ToString()})Assert.IsFalse(prompt.Contains(excluded),excluded);
        Assert.Contains("规则文字",rules.NegativePrompt);
        Assert.Contains("8:5",prompt);Assert.Contains("底部40%",prompt);Assert.Contains("绝对纯白",prompt);Assert.IsFalse(rules.ImageInstructions["logo"].Contains("按钮"));Assert.Contains("界面控件",rules.NegativePrompt);
    }
    [TestMethod]public void MissingDrawingInstructionsFailClosed(){
        using var stream=typeof(ShopDesignRules).Assembly.GetManifestResourceStream("PlatformAdmin.API.AiRules.shop-design.rules.json")!;
        using var reader=new StreamReader(stream);var json=System.Text.Json.Nodes.JsonNode.Parse(reader.ReadToEnd())!;
        json["imageInstructions"]!.AsObject().Remove("logo");
        Assert.ThrowsExactly<InvalidOperationException>(()=>ShopDesignRules.Parse(json.ToJsonString()));
    }
    [TestMethod]public void ReferenceImagesAreIncludedInDesignBudget(){
        var values=new Dictionary<string,string?>{["AiDesign:Enabled"]="true",["AiDesign:ApiKey"]="synthetic",["AiDesign:Endpoint"]="https://test.cn-beijing.maas.aliyuncs.com/compatible-mode/v1/images/generations",["AiDesign:PricePerImage"]="0.18",["AiDesign:PricePerInputImage"]="0.02",["AiDesign:PriceVersion"]="test",["AiDesign:DailyBudgetPerShop"]="1"};
        var provider=new ShopDesignProvider(new ConfigurationBuilder().AddInMemoryCollection(values).Build(),new NoDesignClients());
        var settings=provider.Settings()!;
        Assert.AreEqual(0.18m,settings.Cost(false));Assert.AreEqual(0.20m,settings.Cost(true));
        values["AiDesign:DailyBudgetPerShop"]="0.19";
        Assert.ThrowsExactly<InvalidOperationException>(()=>new ShopDesignProvider(new ConfigurationBuilder().AddInMemoryCollection(values).Build(),new NoDesignClients()).Settings());
    }
    [TestMethod]public void MissingRulesAndUnsafeProviderConfigurationFailClosed(){
        var rules=ShopDesignRules.Read();Assert.Contains("[FACTS]",rules.Text);Assert.IsGreaterThan(10,rules.Hash.Length);
        Assert.ThrowsExactly<InvalidOperationException>(()=>ShopDesignRules.Parse("{\"schemaVersion\":2}"));
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["AiDesign:Enabled"]="true",["AiDesign:ApiKey"]="test",["AiDesign:Endpoint"]="http://localhost:1/private"}).Build();
        Assert.ThrowsExactly<InvalidOperationException>(()=>new ShopDesignProvider(config,new NoDesignClients()).Settings());
    }
    private sealed class NoDesignClients:IHttpClientFactory{public HttpClient CreateClient(string name)=>throw new InvalidOperationException();}
}
