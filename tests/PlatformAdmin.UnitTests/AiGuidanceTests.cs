using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Platform.AI;
using eShop.PlatformAdmin.API;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class AiGuidanceTests
{
    private static readonly Guid Actor=Guid.NewGuid();
    private string _name="",_connection="",_master="";
    private IConfigurationRoot Config(Dictionary<string,string?>? extra=null)
    {
        var values=new Dictionary<string,string?> { ["ConnectionStrings:platformdb"]=_connection,
            ["AiGuidance:Enabled"]="true",["AiGuidance:Qwen:ApiKey"]="isolated-test-not-a-secret" };
        if(extra is not null)foreach(var pair in extra)values[pair.Key]=pair.Value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
    [TestInitialize]
    public async Task Initialize()
    {
        var master=Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if(string.IsNullOrWhiteSpace(master))Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION to isolated PostgreSQL.");
        _master=new NpgsqlConnectionStringBuilder(master){Database="postgres",Pooling=false}.ConnectionString;
        _name="eshop_ai_test_"+Guid.NewGuid().ToString("N");
        _connection=new NpgsqlConnectionStringBuilder(master){Database=_name,Pooling=false}.ConnectionString;
        await using var db=new NpgsqlConnection(_master);await db.OpenAsync();
        await db.ExecuteAsync($"CREATE DATABASE \"{_name}\"");
        await using var isolated=new NpgsqlConnection(_connection);await isolated.OpenAsync();
        await isolated.ExecuteAsync("CREATE SCHEMA dbo; CREATE TABLE dbo.Shop(id integer PRIMARY KEY); INSERT INTO dbo.Shop VALUES(1),(2);");
        var assembly=typeof(PlatformAdminRepository).Assembly;
        await using var schema=assembly.GetManifestResourceStream("PlatformAdmin.API.AiGuidance.Schema.sql")!;
        using var reader=new StreamReader(schema);await isolated.ExecuteAsync(await reader.ReadToEndAsync());
    }
    [TestCleanup]
    public async Task Cleanup()
    {
        if(_name.Length==0)return;
        await using var db=new NpgsqlConnection(_master);await db.OpenAsync();
        await db.ExecuteAsync($"DROP DATABASE IF EXISTS \"{_name}\" WITH(FORCE)");
    }
    private static OpeningAiQuestion Question()=>new(Guid.NewGuid(),"funds","期初后投入不能再冲减吗？");
    private OpeningAiGuidance Service(IConfiguration config,Provider provider)=>new(new Context(),new(provider,config),new(config));

    [TestMethod]
    public async Task AiGuidance_ReplayCountsOnceAndSeparatesShopTotals()
    {
        var config=Config();var provider=new Provider();var service=Service(config,provider);var question=Question();
        var answer=await service.AskAsync(1,Actor,question,default);
        Assert.AreEqual("Model",answer.Source);Assert.AreEqual(0.000243m,answer.EstimatedCost);
        Assert.AreEqual(0m,answer.ShopCharge);Assert.AreEqual("FUNDS",answer.Rules.Single().Id);
        var replay=await service.AskAsync(1,Actor,question,default);
        Assert.Contains("重放",replay.Notice);Assert.AreEqual(1,provider.Calls);
        var conflict=await Assert.ThrowsExactlyAsync<AiGuidanceException>(()=>service.AskAsync(1,Actor,question with {Question="changed"},default));
        Assert.AreEqual(409,conflict.Status);
        var ledger=new AiGuidanceLedger(config);var own=await ledger.UsageAsync(1,default);var other=await ledger.UsageAsync(2,default);
        Assert.AreEqual(1000L,own.InputTokens);Assert.AreEqual(100L,own.CachedInputTokens);Assert.AreEqual(70L,own.OutputTokens);
        Assert.HasCount(1,own.Items);Assert.AreEqual(0L,other.InputTokens);Assert.HasCount(0,other.Items);
        Assert.Contains("opening-rules",provider.Request!);Assert.Contains("FUNDS",provider.Request!);
    }
    [TestMethod]
    public async Task AiGuidance_InvalidCitationUsesRulesButStillRecordsActualUsage()
    {
        var config=Config();var provider=new Provider {Rule="INVENTED"};
        var answer=await Service(config,provider).AskAsync(1,Actor,Question(),default);
        Assert.AreEqual("RulesOnly",answer.Source);Assert.IsNotNull(answer.Usage);
        Assert.AreEqual("InvalidResponse",(await new AiGuidanceLedger(config).UsageAsync(1,default)).Items.Single().State);
        Assert.AreEqual(0m,answer.ShopCharge);
    }
    [TestMethod]
    public async Task AiGuidance_MissingUsageReservesBudgetWithoutInventingTokensOrRetrying()
    {
        var config=Config();var provider=new Provider {MissingUsage=true};var question=Question();var service=Service(config,provider);
        var answer=await service.AskAsync(1,Actor,question,default);
        Assert.IsNull(answer.Usage);Assert.IsNull(answer.EstimatedCost);
        var usage=await new AiGuidanceLedger(config).UsageAsync(1,default);
        Assert.AreEqual("NeedsReconciliation",usage.Items.Single().State);Assert.IsTrue(usage.ReservedCost>0);
        await Assert.ThrowsExactlyAsync<AiGuidanceException>(()=>service.AskAsync(1,Actor,question,default));Assert.AreEqual(1,provider.Calls);
    }
    [TestMethod]
    public async Task AiGuidance_UnauthorizedAndUnconfiguredNeverCallProvider()
    {
        var config=Config(new(){["AiGuidance:Enabled"]="false"});var provider=new Provider();var service=Service(config,provider);
        var denied=await Assert.ThrowsExactlyAsync<AiGuidanceException>(()=>service.AskAsync(2,Actor,Question(),default));Assert.AreEqual(403,denied.Status);
        var fallback=await service.AskAsync(1,Actor,Question(),default);
        Assert.AreEqual("RulesOnly",fallback.Source);Assert.IsNull(fallback.Usage);Assert.AreEqual(0,provider.Calls);
        Assert.HasCount(0,(await new AiGuidanceLedger(config).UsageAsync(1,default)).Items);
    }
    [TestMethod]
    public async Task AiGuidance_ConcurrentReservationsRespectSharedPlatformBudget()
    {
        var config=Config(new(){["AiGuidance:MonthlyPlatformBudgetCny"]="0.07"});var ledger=new AiGuidanceLedger(config);
        var model=new AiGuidanceModel(new Provider(),config).ReadConfig()!;
        async Task<bool> Reserve(int shop)
        {
            try{await ledger.ReserveAsync(shop,Actor,Question(),Guid.NewGuid().ToString(),"context",model,0.04m,default);return true;}
            catch(AiGuidanceException e)when(e.Status==429){return false;}
        }
        Assert.AreEqual(1,(await Task.WhenAll(Reserve(1),Reserve(2))).Count(x=>x));
    }
    [TestMethod]
    public async Task AiGuidance_DeepSeekUsesItsPayloadUsageAndPriceSnapshot()
    {
        var config=Config(new(){["AiGuidance:Provider"]="DeepSeek",["AiGuidance:DeepSeek:ApiKey"]="test"});var provider=new Provider();
        var answer=await Service(config,provider).AskAsync(1,Actor,Question(),default);
        Assert.AreEqual("DeepSeek",answer.Provider);Assert.AreEqual(0.002364m,answer.EstimatedCost);
        Assert.Contains("api.deepseek.com",provider.Endpoint!);Assert.Contains("thinking",provider.Request!);
        Assert.Contains("deepseek-flash-peak",(await new AiGuidanceLedger(config).UsageAsync(1,default)).Items.Single().PriceVersion);
    }
    [TestMethod]
    public void AiGuidance_RejectsInvalidTokensAndUnknownModelRatesAndUsesShanghaiMonth()
    {
        Assert.ThrowsExactly<InvalidDataException>(()=>AiGuidanceModel.Cost(new(2,3,1),new("test",1,1,1)));
        var config=Config(new(){["AiGuidance:Qwen:Model"]="another-model",["AiGuidance:Qwen:PriceVersion"]="custom"});
        Assert.ThrowsExactly<InvalidOperationException>(()=>new AiGuidanceModel(new Provider(),config).ReadConfig());
        Assert.AreEqual(new DateTimeOffset(2026,11,30,16,0,0,TimeSpan.Zero),AiGuidanceLedger.MonthStart(new(2026,11,30,16,0,1,TimeSpan.Zero)));
        Assert.ThrowsExactly<ArgumentException>(()=>AiGuidanceRules.For("arbitrary"));
    }
    private sealed class Context:IOpeningAiContextReader
    {
        public Task AuthorizeAsync(int shop,Guid actor,CancellationToken ct)
        {if(shop!=1||actor!=Actor)throw new AiGuidanceException(403,"outside test actor scope");return Task.CompletedTask;}
        public async Task<OpeningAiContext> ReadAsync(int shop,Guid actor,CancellationToken ct)
        {await AuthorizeAsync(shop,actor,ct);return new("{\"shopId\":1,\"savedDraftRevision\":8}",8);}
    }
    private sealed class Provider:HttpMessageHandler,IHttpClientFactory
    {
        public int Calls;public bool MissingUsage;public string Rule="FUNDS";public string? Request,Endpoint;
        public HttpClient CreateClient(string name)=>new(this,false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);Request=await request.Content!.ReadAsStringAsync(ct);Endpoint=request.RequestUri!.ToString();
            var body=new Dictionary<string,object>{["model"]=Endpoint.Contains("deepseek")?"deepseek-flash":"qwen-flash",
                ["choices"]=new[]{new {message=new {content=JsonSerializer.Serialize(new {advice="只读核对，不能冲减期初后资金。",questions=Array.Empty<string>(),ruleIds=new[]{Rule}})}}}};
            if(!MissingUsage)body["usage"]=new {prompt_tokens=1000,completion_tokens=70,prompt_tokens_details=new {cached_tokens=100}};
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json")};
        }
    }
}
