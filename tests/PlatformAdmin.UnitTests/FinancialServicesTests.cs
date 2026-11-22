using System.Text.Json;
using Dapper;
using eShop.Platform.Finance;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class FinancialServicesTests
{
    private string _database="",_master="",_connection="";
    private readonly Fixture _context=new();
    private static readonly Guid AdvisorA=Guid.NewGuid(),AdvisorB=Guid.NewGuid(),Outsider=Guid.NewGuid();
    private FinancialServices Service=>new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {["ConnectionStrings:platformdb"]=_connection}).Build(),_context);
    public TestContext TestContext {get;set;}=null!;
    private CancellationToken Ct=>TestContext.CancellationToken;
    [TestInitialize]
    public async Task Initialize()
    {
        var configured=Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");
        if(string.IsNullOrWhiteSpace(configured))Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION to isolated PostgreSQL.");
        _master=new NpgsqlConnectionStringBuilder(configured){Database="postgres",Pooling=false}.ConnectionString;
        _database="eshop_financial_test_"+Guid.NewGuid().ToString("N");_connection=new NpgsqlConnectionStringBuilder(configured){Database=_database,Pooling=false}.ConnectionString;
        await using var master=new NpgsqlConnection(_master);await master.ExecuteAsync($"CREATE DATABASE \"{_database}\"");
        await using var db=new NpgsqlConnection(_connection);
        await db.ExecuteAsync("CREATE SCHEMA dbo; CREATE TABLE dbo.Person(PersonGuid uuid PRIMARY KEY,Username text,Active boolean,Deleted boolean);");
        foreach(var person in new[]{AdvisorA,AdvisorB})await db.ExecuteAsync("INSERT INTO dbo.Person VALUES(@person,@username,true,false)",new{person,username=person.ToString()});
        await using var stream=typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.FinancialServices.Schema.sql")!;
        using var reader=new StreamReader(stream);await db.ExecuteAsync(await reader.ReadToEndAsync(Ct));
        await Service.Register(Fixture.Owner,new(AdvisorA.ToString(),"顾问甲","期初核对",true),Ct);
        await Service.Register(Fixture.Owner,new(AdvisorB.ToString(),"顾问乙","独立复核",true),Ct);
    }
    [TestCleanup]
    public async Task Cleanup()
    {
        if(_database.Length==0)return;
        Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(_database,"^eshop_financial_test_[a-f0-9]{32}$"));
        await using var db=new NpgsqlConnection(_master);await db.ExecuteAsync($"DROP DATABASE IF EXISTS \"{_database}\" WITH(FORCE)");
    }
    private Task<FinancialServiceCase> Create()=>Service.Create(1,Fixture.Owner,new(Guid.NewGuid(),"期初问题","隔离验收，不改账",Fixture.Voucher,Fixture.Correction),Ct);
    private FinancialServiceGrantRequest Grant(FinancialServiceCase c,Guid advisor,bool read=false,bool review=false,params Guid[] docs)=>new(c.Version,advisor,read,docs,review,DateTimeOffset.UtcNow.AddDays(1));
    private async Task Denied(Func<Task> operation,int status=403)=>Assert.AreEqual(status,(await Assert.ThrowsExactlyAsync<ShopOperationException>(operation)).StatusCode);

    [TestMethod]
    public async Task FinancialServiceOwnerScopeIdempotencyAndDefaultQuestionOnlyGrant()
    {
        var input=new FinancialServiceCreate(Guid.NewGuid(),"问题","明确事实",Fixture.Voucher);
        var item=await Service.Create(1,Fixture.Owner,input,Ct);
        Assert.AreEqual(item.Id,(await Service.Create(1,Fixture.Owner,input,Ct)).Id);
        await Denied(async()=>await Service.Create(1,Fixture.Owner,input with {Question="不同事实"},Ct),409);
        await Denied(async()=>await Service.List(1,Outsider,Ct));
        await Denied(async()=>await Service.OwnerAction(2,item.Id,Fixture.OtherOwner,item.Version,"close",Ct));
        await Denied(async()=>await Service.Material(item.Id,AdvisorA,Ct));
        item=await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA),Ct);
        Assert.AreEqual(1,(await Service.Inbox(AdvisorA,Ct)).Length);
        Assert.IsNull((await Service.Material(item.Id,AdvisorA,Ct)).Voucher);
        await Denied(async()=>await Service.Document(item.Id,Fixture.DocumentA,AdvisorA,Ct));
        await Denied(async()=>await Service.Material(item.Id,AdvisorB,Ct));
        Assert.AreEqual(0,_context.DocumentCalls);
    }
    [TestMethod]
    public async Task FinancialServiceMaterialAndDocumentsStayWithinExplicitVoucherAndFileScope()
    {
        var item=await Create();
        await Denied(async()=>await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA,true,false,Guid.NewGuid()),Ct),400);
        item=await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA,true,false,Fixture.DocumentA),Ct);
        var material=await Service.Material(item.Id,AdvisorA,Ct);
        Assert.AreEqual(Fixture.Voucher,material.Voucher!.Header.VoucherKey);Assert.AreEqual(Fixture.DocumentA,material.Voucher.Documents!.Single().DocumentKey);
        Assert.IsNull(material.Correction);
        await Denied(async()=>await Service.Document(item.Id,Fixture.DocumentB,AdvisorA,Ct));
        await Service.Document(item.Id,Fixture.DocumentA,AdvisorA,Ct);Assert.AreEqual(1,_context.DocumentCalls);
        await Denied(async()=>await Service.Advise(item.Id,AdvisorA,new(item.Version-1,"陈旧操作"),Ct),409);
        await using var db=new NpgsqlConnection(_connection);
        Assert.AreEqual(1L,await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.FinancialServiceAudit WHERE Action='ReadDocument'"));
    }
    [TestMethod]
    public async Task FinancialServiceRevokeExpiryAndLiveAdvisorSuspensionStopFurtherAccess()
    {
        var item=await Create();item=await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA,true),Ct);
        item=await Service.OwnerAction(1,item.Id,Fixture.Owner,item.Version,"revoke",Ct);
        await Denied(async()=>await Service.Material(item.Id,AdvisorA,Ct));Assert.AreEqual(0,(await Service.Inbox(AdvisorA,Ct)).Length);
        item=await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA,true),Ct);
        await using var db=new NpgsqlConnection(_connection);
        var expired=item with {Grant=item.Grant! with {ExpiresAt=DateTimeOffset.UtcNow.AddSeconds(-1)}};
        await db.ExecuteAsync("UPDATE dbo.FinancialServiceCase SET Payload=CAST(@json AS jsonb) WHERE Id=@Id",new{item.Id,json=JsonSerializer.Serialize(expired)});
        await Denied(async()=>await Service.Material(item.Id,AdvisorA,Ct));
        item=await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA,true),Ct);
        await Service.Register(Fixture.Owner,new(AdvisorA.ToString(),"顾问甲","期初核对",false),Ct);
        await Denied(async()=>await Service.Inbox(AdvisorA,Ct));await Denied(async()=>await Service.Material(item.Id,AdvisorA,Ct));
        await Service.Register(Fixture.Owner,new(AdvisorA.ToString(),"顾问甲","期初核对",true),Ct);
        await db.ExecuteAsync("UPDATE dbo.Person SET Active=false WHERE PersonGuid=@id",new{id=AdvisorA});
        await Denied(async()=>await Service.Material(item.Id,AdvisorA,Ct));
    }
    [TestMethod]
    public async Task FinancialServiceAdviceAuthorCannotReviewAndSecondAdvisorRequiresExplicitReviewScope()
    {
        var item=await Create();item=await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA,true),Ct);
        await Denied(async()=>await Service.Review(item.Id,AdvisorA,new(item.Version,1,true,"核查"),Ct));
        item=await Service.Advise(item.Id,AdvisorA,new(item.Version,"先核查原单，再准备更正草稿。"),Ct);
        item=await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA,true,true),Ct);
        await Denied(async()=>await Service.Review(item.Id,AdvisorA,new(item.Version,1,true,"自审"),Ct));
        Assert.AreEqual(0,_context.ReviewCalls);
        item=await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorB,true,true),Ct);
        item=await Service.Review(item.Id,AdvisorB,new(item.Version,1,true,"另一人核对原单和科目。"),Ct);
        Assert.AreEqual("Approved",item.ReviewResult);Assert.AreEqual(1,_context.ReviewCalls);
        Assert.IsTrue(item.Events.Any(e=>e.Action=="Advice"));Assert.IsTrue(item.Events.Any(e=>e.Action=="Review"));
        item=await Service.OwnerAction(1,item.Id,Fixture.Owner,item.Version,"acknowledge",Ct);
        Assert.AreEqual("Acknowledged",item.State);
        item=await Service.OwnerAction(1,item.Id,Fixture.Owner,item.Version,"close",Ct);
        await Denied(async()=>await Service.Material(item.Id,AdvisorB,Ct));
        await Denied(async()=>await Service.Advise(item.Id,AdvisorB,new(item.Version,"关闭后写入"),Ct));
    }
    [TestMethod]
    public async Task FinancialServiceRejectsUnregisteredSelfAndExcessiveOrBlindReviewGrants()
    {
        var item=await Create();
        await Denied(async()=>await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,Fixture.Owner),Ct));
        await Denied(async()=>await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,Outsider),Ct));
        await Denied(async()=>await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA) with {ExpiresAt=DateTimeOffset.UtcNow.AddDays(31)},Ct),400);
        await Denied(async()=>await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA,false,true),Ct),400);
        _context.Submitter=AdvisorA;
        await Denied(async()=>await Service.Grant(1,item.Id,Fixture.Owner,Grant(item,AdvisorA,true,true),Ct));
        Assert.AreEqual(0,_context.ReviewCalls);
    }
    private sealed class Fixture:IFinancialServiceContext
    {
        internal static readonly Guid Owner=Guid.NewGuid(),OtherOwner=Guid.NewGuid(),Voucher=Guid.NewGuid(),Correction=Guid.NewGuid(),DocumentA=Guid.NewGuid(),DocumentB=Guid.NewGuid();
        internal Guid Submitter=Owner;internal int ReviewCalls,DocumentCalls;
        public Task<string> OwnerAsync(int shop,Guid actor,CancellationToken ct)
            =>Task.FromResult((shop==1&&actor==Owner||shop==2&&actor==OtherOwner)?"隔离店" :throw FinancialServices.Denied());
        public Task<FinancialServiceMaterial> MaterialAsync(int shop,Guid voucher,Guid? correction,CancellationToken ct)
        {
            if(shop!=1||voucher!=Voucher||correction is not null&&correction!=Correction)throw FinancialServices.Denied();
            return Task.FromResult(new FinancialServiceMaterial(new(new(1,Voucher,"VC1","2026-11-12",1,"ManualReceipt",Guid.NewGuid(),1,100,100,false,null,null,null,null),[],Documents:[new(DocumentA,"a.png","image/png",10,DateTime.UtcNow),new(DocumentB,"b.png","image/png",10,DateTime.UtcNow)]),
                correction is null?null:new(Correction,Voucher,"VC1",DateOnly.FromDateTime(DateTime.UtcNow),"原因","依据",[],"hash","hash","Submitted",1,Submitter,DateTimeOffset.UtcNow)));
        }
        public Task<ShopVoucherDocumentUpload> DocumentAsync(int shop,Guid voucher,Guid document,CancellationToken ct)
        {Assert.AreEqual(1,shop);Assert.AreEqual(Voucher,voucher);DocumentCalls++;return Task.FromResult(new ShopVoucherDocumentUpload(document,"a.png","image/png",[1]));}
        public Task<string> ReviewAsync(int shop,Guid voucher,Guid correction,Guid actor,FinancialServiceReviewRequest input,CancellationToken ct)
        {Assert.AreEqual(1,shop);Assert.AreEqual(Voucher,voucher);Assert.AreEqual(Correction,correction);ReviewCalls++;return Task.FromResult(input.Approve?"Approved":"Rejected");}
    }
}
