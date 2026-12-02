using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Platform.AI;
using eShop.PlatformBilling;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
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
    public async Task HeadquartersEntryUsesRealAuthorizationPeriodAndSeparateUsage()
    {
        var config=Config();
        var provider=new Provider { Rule="HQ_VOUCHER_ENTRY", Entry=new("股东出资到账",[new("1002",1000,0),new("4001",0,1000)]) };
        var service=Service(config,provider);
        await using var db=new NpgsqlConnection(_connection);
        await db.ExecuteAsync("""
            CREATE TABLE dbo.Person(id integer, personguid uuid, active bool, deleted bool);
            CREATE TABLE dbo.CustomerRole(id integer, systemname text, active bool);
            CREATE TABLE dbo.PersonRoles(person_id integer, customerrole_id integer);
            INSERT INTO dbo.Person VALUES(1,@Actor,true,false);
            INSERT INTO dbo.CustomerRole VALUES(1,'PlatformAdministrators',true);
            INSERT INTO dbo.PersonRoles VALUES(1,1);
            CREATE SCHEMA platform_finance;
            CREATE TABLE platform_finance.opening_record(confirmed bool,opening_date date);
            INSERT INTO platform_finance.opening_record VALUES(true,'2026-01-01');
            CREATE TABLE platform_finance.gl_period(period date,closed bool);
            INSERT INTO platform_finance.gl_period VALUES('2026-10-01',true);
            CREATE TABLE platform_finance.gl_account(code text,name text,requires_bank bool);
            INSERT INTO platform_finance.gl_account VALUES('1002','银行存款',true),('4001','实收资本',false);
            CREATE TABLE platform_finance.bank_account(district_id uuid,active bool);
            INSERT INTO platform_finance.bank_account VALUES(NULL,true);
            """,new {Actor});
        var repo=new PlatformAdminRepository(config);
        var admin=new DefaultHttpContext{User=new ClaimsPrincipal(new ClaimsIdentity([new Claim("global_person_id",Actor.ToString())],"test"))};
        var captain=new DefaultHttpContext{User=new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("global_person_id",Guid.NewGuid().ToString()),new Claim(ClaimTypes.Role,"CommunityCaptain")],"test"))};
        var input=new PlatformVoucherAiQuestion(Guid.NewGuid(),new(2026,11,1),"股东出资1000元已到账");
        Task<IResult> Ask(PlatformVoucherAiQuestion question,HttpContext context)=>
            PlatformFeeAccounting.HeadquartersVoucherGuidanceAsync(question,context,repo,config,service,default);
        Assert.IsInstanceOfType<ForbidHttpResult>(await Ask(input,captain));
        Assert.AreEqual(409,((IStatusCodeHttpResult)await Ask(input with {PostingDate=new(2026,10,1)},admin)).StatusCode);
        Assert.AreEqual(0,provider.Calls);
        var answer=(OpeningAiAnswer)((IValueHttpResult)await Ask(input,admin)).Value!;
        Assert.IsNotNull(answer.SuggestedEntry);
        Assert.AreEqual("4001",answer.SuggestedEntry.Lines[1].AccountCode);
        Assert.Contains(AiGuidanceRules.DocumentHash,provider.Request!);
        Assert.IsInstanceOfType<Ok<OpeningAiAnswer>>(await Ask(input,admin));
        Assert.AreEqual(409,((IStatusCodeHttpResult)await Ask(input with {PostingDate=new(2026,11,2)},admin)).StatusCode);
        Assert.AreEqual(1,provider.Calls);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM billing.headquarters_voucher_ai_usage WHERE state='Completed' AND rules_hash IS NOT NULL"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM billing.ai_usage"));
    }

    [TestMethod]
    public async Task VoucherEntryUsesRedactedScopeAndMetersOnlyOneCall()
    {
        var config=Config();
        var provider=new Provider { Rule="VOUCHER_ENTRY_ACCOUNTS", Entry=new("股东出资到账",[new("1002",1000,0),new("3101",0,1000)]) };
        var service=Service(config,provider);
        var input=new OpeningAiQuestion(Guid.NewGuid(),"voucher-entry","股东出资1000元已到账，账号1234567890123456",PostingDate:new(2026,12,2));
        await Assert.ThrowsExactlyAsync<AiGuidanceException>(()=>service.AskAsync(2,Actor,input,default));
        Assert.AreEqual(0,provider.Calls);
        var answer=await service.AskAsync(1,Actor,input,default);
        Assert.IsNotNull(answer.SuggestedEntry);
        Assert.AreEqual(1000m,answer.SuggestedEntry.Lines[1].Credit);
        Assert.Contains(AiGuidanceRules.DocumentHash,provider.Request!);
        Assert.DoesNotContain("1234567890123456",provider.Request!);
        Assert.IsNotNull((await service.AskAsync(1,Actor,input,default)).SuggestedEntry);
        Assert.AreEqual(1,provider.Calls);
        Assert.HasCount(1,(await new AiGuidanceLedger(config).UsageAsync(1,default)).Items);
    }

    [TestMethod]
    public async Task AiGuidance_VoucherDraftAcceptsBalancedProposalAndRejectsUnsafeOrUnconfirmedFields()
    {
        var date=DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd");
        var draft=new VoucherAiDraft(date,"投入资本误记应收，申请科目重分类","以操作员陈述核对原单，须独立复核",[new("1122",100000,0),new("3101",0,100000)]);
        var provider=new Provider {Rule="CORRECTION",Draft=draft};var service=Service(Config(),provider);
        var input=new OpeningAiQuestion(Guid.NewGuid(),"voucher-correction","已核对原单，这笔10万元为店主投入资本，非借款及客户还款，现金金额和账户无误，仅分类有误。",VoucherKey:Context.Voucher);
        var accepted=await service.AskAsync(1,Actor,input,default);
        Assert.IsNotNull(accepted.SuggestedVoucher);Assert.Contains(input.Question,accepted.SuggestedVoucher.Evidence);
        Assert.AreEqual(0m,accepted.ShopCharge);
        foreach(var invalid in new[] {
            draft with {Lines=[new("1001",100000,0),new("3101",0,100000)]},
            draft with {Lines=[new("1122",99999,0),new("3101",0,100000)]},
            draft with {PostingDate="1999-01-01"},
            draft with {Lines=[new("999999",100000,0),new("3101",0,100000)]},
            draft with {Lines=[new("3101",100000,0),new("1122",0,100000)]},
            draft with {Lines=[new("1122",100000,0),new("1122",0,100000)]}
        })
        {
            provider.Draft=invalid;
            var rejected=await service.AskAsync(1,Actor,input with {RequestId=Guid.NewGuid()},default);
            Assert.IsNull(rejected.SuggestedVoucher);Assert.IsFalse(string.IsNullOrWhiteSpace(rejected.DraftNotice));
        }
        provider.Draft=draft;provider.Questions=["请确认是借款还是投入资本？"];
        Assert.IsNull((await service.AskAsync(1,Actor,input with {RequestId=Guid.NewGuid()},default)).SuggestedVoucher);
        provider.Questions=[];provider.Advice=new string('长',100);
        Assert.IsNotNull((await service.AskAsync(1,Actor,input with {RequestId=Guid.NewGuid()},default)).SuggestedVoucher);
        provider.Rule="INVENTED";
        Assert.IsNull((await service.AskAsync(1,Actor,input with {RequestId=Guid.NewGuid()},default)).SuggestedVoucher);
    }

    [TestMethod]
    public async Task AiGuidance_VoucherCorrectionUsesSelectedVoucherRulesAndMeteringWithoutWritingAccounts()
    {
        var provider=new Provider {Rule="CORRECTION"};var config=Config();var service=Service(config,provider);
        var question=new OpeningAiQuestion(Guid.NewGuid(),"voucher-correction","这张凭证更正前应核查什么？",VoucherKey:Context.Voucher);
        var result=await service.AskAsync(1,Actor,question,default);
        Assert.AreEqual("Model",result.Source);Assert.AreEqual(0m,result.ShopCharge);
        Assert.Contains("selectedVoucher",provider.Request!);Assert.Contains("CORRECTION_EVIDENCE",provider.Request!);
        Assert.Contains("本凭证",result.Notice);
        await service.AskAsync(1,Actor,question,default);Assert.AreEqual(1,provider.Calls);
        var row=(await new AiGuidanceLedger(config).UsageAsync(1,default)).Items.Single();
        Assert.AreEqual("voucher-correction",row.Field);Assert.AreEqual(1000L,row.InputTokens);Assert.AreEqual(70L,row.OutputTokens);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<AiGuidanceException>(()=>service.AskAsync(1,Actor,question with {VoucherKey=null},default))).Status);
        Assert.AreEqual(403,(await Assert.ThrowsExactlyAsync<AiGuidanceException>(()=>service.AskAsync(2,Actor,question,default))).Status);
        Assert.AreEqual(404,(await Assert.ThrowsExactlyAsync<AiGuidanceException>(()=>service.AskAsync(1,Actor,question with {VoucherKey=Guid.NewGuid()},default))).Status);
        Assert.AreEqual(1,provider.Calls);
    }

    [TestMethod]
    public async Task AiGuidance_ReplayCountsOnceAndSeparatesShopTotals()
    {
        var config=Config();var provider=new Provider();var service=Service(config,provider);var question=Question();
        var answer=await service.AskAsync(1,Actor,question,default);
        Assert.AreEqual("Model",answer.Source);Assert.AreEqual(0.000243m,answer.EstimatedCost);
        Assert.AreEqual(0m,answer.ShopCharge);Assert.AreEqual("FUNDS",answer.Rules.Single().Id);
        var replay=await service.AskAsync(1,Actor,question,default);
        Assert.Contains("重放",replay.Notice);Assert.AreEqual(1,provider.Calls);
        CollectionAssert.AreEqual(new[]{"核对资金发生日期。"},replay.Checks);
        CollectionAssert.AreEqual(new[]{"先核对前账。"},replay.Steps);
        var conflict=await Assert.ThrowsExactlyAsync<AiGuidanceException>(()=>service.AskAsync(1,Actor,question with {Question="changed"},default));
        Assert.AreEqual(409,conflict.Status);
        var ledger=new AiGuidanceLedger(config);var own=await ledger.UsageAsync(1,default);var other=await ledger.UsageAsync(2,default);
        Assert.AreEqual(1000L,own.InputTokens);Assert.AreEqual(100L,own.CachedInputTokens);Assert.AreEqual(70L,own.OutputTokens);
        Assert.HasCount(1,own.Items);Assert.AreEqual(0L,other.InputTokens);Assert.HasCount(0,other.Items);
        Assert.Contains("opening-rules",provider.Request!);Assert.Contains("FUNDS",provider.Request!);
        using var sent=JsonDocument.Parse(provider.Request!);
        var contextText=sent.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        using var context=JsonDocument.Parse(contextText);
        Assert.AreEqual(AiGuidanceRules.Version,context.RootElement.GetProperty("rulesVersion").GetString());
        Assert.AreEqual(AiGuidanceRules.DocumentHash,context.RootElement.GetProperty("rulesDocumentSha256").GetString());
        Assert.AreEqual(8,context.RootElement.GetProperty("serverSnapshot").GetProperty("savedDraftRevision").GetInt32());
        await using var db=new NpgsqlConnection(_connection);
        Assert.AreEqual(AiGuidanceRules.Version,await db.ExecuteScalarAsync<string>("SELECT rules_version FROM billing.ai_usage WHERE request_id=@id",new{id=question.RequestId}));
        Assert.AreEqual(OpeningAiGuidance.Hash(contextText),await db.ExecuteScalarAsync<string>("SELECT context_hash FROM billing.ai_usage WHERE request_id=@id",new{id=question.RequestId}));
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
    public void AiGuidance_RequiresShortStructuredSectionsAndPreservesTheirOrder()
    {
        var rules=AiGuidanceRules.For("funds");
        var valid=JsonSerializer.Serialize(new {advice="先核对期初后资金。",checks=new[]{"核对日期。","核对分录。"},steps=new[]{"先查凭证。","再由会计复核。"},questions=new[]{"是否已确认业务性质？"},ruleIds=new[]{"FUNDS"}});
        Assert.IsTrue(OpeningAiGuidance.TryAdvice(valid,rules,out var conclusion,out var questions,out var cited,out var checks,out var steps));
        Assert.AreEqual("先核对期初后资金。",conclusion);Assert.AreEqual("FUNDS",cited.Single().Id);
        CollectionAssert.AreEqual(new[]{"核对日期。","核对分录。"},checks);Assert.AreEqual("先查凭证。",steps[0]);Assert.HasCount(1,questions);
        foreach(var invalid in new[]{
            JsonSerializer.Serialize(new {advice=new string('长',81),checks=Array.Empty<string>(),steps=Array.Empty<string>(),questions=Array.Empty<string>(),ruleIds=new[]{"FUNDS"}}),
            JsonSerializer.Serialize(new {advice="结论",checks=new[]{"一","二","三","四"},steps=Array.Empty<string>(),questions=Array.Empty<string>(),ruleIds=new[]{"FUNDS"}}),
            JsonSerializer.Serialize(new {advice="结论",checks=Array.Empty<string>(),steps=Array.Empty<string>(),questions=new[]{"一","二","三"},ruleIds=new[]{"FUNDS"}}),
            "{\"advice\":\"只有一大段\",\"questions\":[],\"ruleIds\":[\"FUNDS\"]}"})
            Assert.IsFalse(OpeningAiGuidance.TryAdvice(invalid,rules,out _,out _,out _,out _,out _));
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
        internal static readonly Guid Voucher=Guid.NewGuid();
        public async Task<OpeningAiContext> ReadVoucherAsync(int shop,Guid actor,Guid voucher,CancellationToken ct)
        {
            await AuthorizeAsync(shop,actor,ct);
            if(voucher!=Voucher)throw new AiGuidanceException(404,"outside voucher scope");
            var today=DateTime.UtcNow.AddHours(8);
            return new(JsonSerializer.Serialize(new {selectedVoucher=true,receiptMentionsCapital=true,documentsSentToModel=false,
                canRequestClassificationReview=true,TotalDebit=100000m,
                entries=new[]{new {AccountCode="1001",Debit=100000m,Credit=0m},new {AccountCode="1122",Debit=0m,Credit=100000m}},
                periods=new[]{new {Year=today.Year,Month=today.Month,Status=0}},
                availableNonFundAccounts=new[]{new {AccountCode="1122",Name="应收账款"},new {AccountCode="3101",Name="实收资本"}}}),0);
        }
        public Task AuthorizeAsync(int shop,Guid actor,CancellationToken ct)
        {if(shop!=1||actor!=Actor)throw new AiGuidanceException(403,"outside test actor scope");return Task.CompletedTask;}
        public async Task<OpeningAiContext> ReadVoucherEntryAsync(int shop,Guid actor,DateOnly postingDate,CancellationToken ct)
        {await AuthorizeAsync(shop,actor,ct);return new("""{"accounts":[{"code":"1002"},{"code":"3101"}]}""",0);}
        public async Task<OpeningAiContext> ReadAsync(int shop,Guid actor,CancellationToken ct)
        {await AuthorizeAsync(shop,actor,ct);return new("{\"shopId\":1,\"savedDraftRevision\":8}",8);}
    }
    private sealed class Provider:HttpMessageHandler,IHttpClientFactory
    {
        public int Calls;public bool MissingUsage;public string Rule="FUNDS";public string? Request,Endpoint;
        public VoucherAiDraft? Draft;public string[] Questions=[];
        public VoucherEntryAiSuggestion? Entry;
        public string Advice="只读核对，不能冲减期初后资金。";
        public HttpClient CreateClient(string name)=>new(this,false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);Request=await request.Content!.ReadAsStringAsync(ct);Endpoint=request.RequestUri!.ToString();
            var body=new Dictionary<string,object>{["model"]=Endpoint.Contains("deepseek")?"deepseek-flash":"qwen-flash",
                ["choices"]=new[]{new {message=new {content=JsonSerializer.Serialize(new {advice=Advice,checks=new[]{"核对资金发生日期。"},steps=new[]{"先核对前账。"},questions=Questions,ruleIds=new[]{Rule},draft=Draft,entry=Entry},new JsonSerializerOptions(JsonSerializerDefaults.Web))}}}};
            if(!MissingUsage)body["usage"]=new {prompt_tokens=1000,completion_tokens=70,prompt_tokens_details=new {cached_tokens=100}};
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json")};
        }
    }
}
