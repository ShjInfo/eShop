using System.Net;
using System.Text.Json.Nodes;
using eShop.PlatformBilling;
namespace eShop.WebApp.UnitTests;
public sealed partial class CommerceBackend
{
    public List<(string Path,JsonObject? Body)> MaintenanceWrites{get;}=[];
    public bool LoseMaintenanceResponse{get;set;}
    public bool MaintenanceCommunityFixture{get;set;}
    public string? PlatformFinanceLegalName { get; set; }
    public bool PlatformFinanceLayoutFixture { get; set; }
    public bool HeadquartersVoucherFixture { get; set; }
    public List<JsonObject> HeadquartersVoucherQuestions { get; } = [];
    public long MaintenanceVersion{get;private set;}=7;
    public long WeatherRevision{get;private set;}=7;
    public bool WeatherEnabled{get;private set;}
    public static readonly Guid WorkId=Guid.Parse("99999999-9999-9999-9999-999999999999");
    private async Task<HttpResponseMessage?> RespondMaintenanceAsync(HttpRequestMessage request){
        var path=request.RequestUri!.AbsolutePath;var subject=request.Headers.Authorization?.Parameter;
        if(path=="/api/catalog/items"&&request.Method==HttpMethod.Get)return Json(new{pageIndex=0,pageSize=20,count=1,data=new[]{new{id=1,name="平台模板测试商品",price=5}}});
        if(MaintenanceCommunityFixture&&path==$"/api/community-captains/districts/{CommunityId}/center-suggestion")return subject=="admin"?Json(new{districtId=CommunityId,version=MaintenanceVersion,totalShops=1,usedShops=1,center=new{latitude=36.85,longitude=121.73}}):new(HttpStatusCode.Forbidden);
        if(MaintenanceCommunityFixture&&path=="/api/community-captains")return Json(new{actor=new{id=Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),name="测试团长",admin=false},districts=new[]{new{id=CommunityId,name="测试辖区",captainId=Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),version=MaintenanceVersion,active=true,shops=new[]{10},customers=Array.Empty<Guid>(),work=new[]{new{id=WorkId,kind="投诉",title="测试事项",state="待受理",detail="核对事实"}},decisions=Array.Empty<object>(),notices=Array.Empty<object>()}},meetings=Array.Empty<object>(),shops=new[]{new{id=10,name="测试店铺"}},people=Array.Empty<object>()});
        if (PlatformFinanceLayoutFixture && path == "/api/governance/ledger/status" && request.Method == HttpMethod.Get)
            return subject == "admin"
                ? Json(new PlatformLedgerMonthStatus("2026-11", "published", 250, 100, 150, 1, 1, 0.02m, "隔离验收", DateTime.UtcNow, 2))
                : new(HttpStatusCode.Forbidden);
        var communityCommand=MaintenanceCommunityFixture&&path==$"/api/community-captains/districts/{CommunityId}/commands";
        if(!path.StartsWith("/api/platform/",StringComparison.Ordinal)&&!communityCommand)return null;
        if(!communityCommand&&subject is not ("admin" or "finance"))return new(HttpStatusCode.Forbidden);
        if (HeadquartersVoucherFixture && path == "/api/platform/fee-report/accounting/journal" && request.Method == HttpMethod.Get)
            return Json(new PlatformJournalPage("2026-12", new(2025, 1, 1), false,
                [new("1002", "银行存款", true), new("4001", "实收资本", false)], [new(1, "隔离银行")], []));
        if (HeadquartersVoucherFixture && path == "/api/platform/fee-report/accounting/journal/trial" && request.Method == HttpMethod.Get)
            return Json(new PlatformJournalTrial(0, 0, []));
        if (HeadquartersVoucherFixture && path == "/api/platform/fee-report/accounting/journal/guidance" && request.Method == HttpMethod.Post)
        {
            if (subject != "admin") return new(HttpStatusCode.Forbidden);
            var input = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!.AsObject();
            HeadquartersVoucherQuestions.Add(input);
            var confirmed = input["Question"]!.GetValue<string>().Contains("股东出资");
            return Json(new { advice = confirmed ? "已生成两条待核对分录。" : "请先确认来款性质。",
                questions = confirmed ? Array.Empty<string>() : new[] { "来款是股东出资还是借款？" },
                suggestedEntry = confirmed ? new { summary = "股东出资到账", lines = new[] {
                    new { accountCode = "1002", debit = 1000, credit = 0 }, new { accountCode = "4001", debit = 0, credit = 1000 } } } : null,
                rulesVersion = "synthetic-rules", notice = "隔离样例", shopCharge = 0 });
        }
        if (PlatformFinanceLayoutFixture && request.Method == HttpMethod.Get)
        {
            PlatformFeeBankAccount[] banks = [new(1, "验收银行")];
            var day = new DateOnly(2026, 11, 1);
            switch (path)
            {
                case "/api/platform/fee-report":
                    PlatformFeeShop[] shops =
                    [
                        new(10, "甲店", 1000, 10, 199, null, 209, 9, "TOOL-10", "BILL-10", false, day, 10),
                        new(20, "乙店", 600, 6, 0, null, 6, 1, "TOOL-20", "BILL-20", false, day, 20),
                        new(30, "丙店", null, null, null, null, null, 0, null, null, false, null, null),
                        new(40, "丁店", 500, 5, 0, 5, null, 0, "TOOL-40", null, false, null, null)
                    ];
                    var summary = new PlatformFeeSummary(CommunityId, "验收小区", 4, 5, 2100, 21, 199, 5, 215, 10, 205, 1, 1, 0, shops);
                    return Json(new PlatformFeeReport("2026-11", summary with { DistrictId = Guid.Empty, Name = "全平台合计", Shops = [] }, [summary]));
                case "/api/platform/fee-report/accounting/header":
                    return Json(new PlatformFeeAccountingHeader(PlatformFinanceLegalName, banks));
                case "/api/platform/fee-report/accounting/legacy-receipts":
                    return Json(new PlatformLegacyReceipt[]
                    {
                        new(1, 10, "甲店", "LEGACY-10", day, 9, null, null, null, null, null, null),
                        new(2, 20, "乙店", "LEGACY-20", day, 1, null, null, null, null, null, null)
                    });
                case "/api/platform/responsibility-centers":
                    return Json(new PlatformResponsibilityReport("2026-11", [new("hq", "总部", true, 0, 0, 0, 0, 0, 0, 0, 0)],
                        new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), banks, []));
                case "/api/platform/responsibility-centers/expenses/headquarters":
                    return Json(new PlatformExpenseBook(0, []));
            }
        }
        if (path == "/api/platform/fee-report/accounting" && request.Method == HttpMethod.Get)
            return Json(new eShop.PlatformBilling.PlatformFeeAccountingReport("2026-11", new(PlatformFinanceLegalName, []),
                new(0, 0, 0, 0, 50, 0, 0, 50, 0, 50), [],
                [new(1, 10, "测试店铺", "bill", "GB-1-10", new(2026, 11, 1), 0, 0, 0, null, false, 1, 50, 50)], false));
        if (path == "/api/platform/fee-report" && request.Method == HttpMethod.Get)
            return Json(new eShop.PlatformBilling.PlatformFeeReport("2026-11",
                new(Guid.Empty, "全平台合计", 3, 5, 750, 7.5m, 199, 206.5m, 206.5m, 50, 156.5m, 1, 1, 0, []),
                [new(Guid.Empty, "未归属小区", 3, 5, 750, 7.5m, 199, 206.5m, 206.5m, 50, 156.5m, 1, 1, 0, [])]));
        if (path == "/api/platform/fee-report/accounting/legacy-receipts" && request.Method == HttpMethod.Get)
            return Json(Array.Empty<eShop.PlatformBilling.PlatformLegacyReceipt>());
        if (path == "/api/platform/fee-report/accounting/reversals" && request.Method == HttpMethod.Get)
            return Json(Array.Empty<eShop.PlatformBilling.PlatformFeeReversal>());
        if (path == "/api/platform/fee-report/accounting/header" && request.Method == HttpMethod.Get)
            return Json(new eShop.PlatformBilling.PlatformFeeAccountingHeader(PlatformFinanceLegalName, []));
        if (path == "/api/platform/fee-report/accounting/opening" && request.Method == HttpMethod.Get)
            return Json(new eShop.PlatformBilling.PlatformOpeningStatus(PlatformFinanceLegalName, null, 0, 0));
        object WeatherState()=>new eShop.Weather.WeatherConfigurationView(WeatherRevision,WeatherEnabled,"test.qweatherapi.com","developer","project","credential",true,true,"SYNTHETIC-PUBLIC-FINGERPRINT","维护后台",DateTimeOffset.UtcNow,[new(CommunityId,"测试平台小区")]);
        if(path=="/api/platform/weather"&&request.Method==HttpMethod.Get)return Json(WeatherState());
        if(path is "/api/platform/weather" or "/api/platform/weather/test")
        {
            var weatherBody=JsonNode.Parse(await request.Content!.ReadAsStringAsync())!.AsObject();var draft=(path.EndsWith("/test")?weatherBody["configuration"]:weatherBody)!;
            if(draft["expectedRevision"]!.GetValue<long>()!=WeatherRevision)return new(HttpStatusCode.Conflict);
            MaintenanceWrites.Add((path,weatherBody.DeepClone().AsObject()));
            if(path.EndsWith("/test"))return Json(new eShop.Weather.WeatherConnectionResult(true,"连接测试通过，本次未保存配置。","测试平台小区",DateTimeOffset.UtcNow,new(true,"","少云","9.2","102","8.1","西北风 3级","69",DateTimeOffset.UtcNow,false,["和风天气","隔离测试来源"])));
            WeatherRevision++;WeatherEnabled=draft["enabled"]!.GetValue<bool>();return Json(WeatherState());
        }
        if(request.Method==HttpMethod.Get){
            if(path=="/api/platform/shop-management/10")return Json(new{id=10,name="测试店铺",isDisabled=false,statusRevision=3});
            if(path=="/api/platform/shop-management")return Json(new[]{new{id=10,name="测试店铺",isDisabled=false,statusRevision=3}});
            if(path=="/api/platform/customers")return Json(new{items=new[]{new{id="target",username="测试客户",active=true,roles=new[]{"Registered"}}},totalCount=1,page=1,pageSize=20});
            if(path=="/api/platform/customers/accounts/target/roles")return Json(new{userId="target",username="测试客户",roles=new[]{"Registered"},options=new[]{"Registered","Cashier"},readOnly=false});
            return Json(Array.Empty<object>());
        }
        var body=request.Content is null?null:JsonNode.Parse(await request.Content.ReadAsStringAsync())?.AsObject();
        if(path.EndsWith("/status",StringComparison.Ordinal)&&path.Contains("shop-management",StringComparison.Ordinal)&&body?["expectedRevision"]?.GetValue<int>()!=3)return new(HttpStatusCode.Conflict);
        if(communityCommand){if(body?["version"]?.GetValue<long>()!=MaintenanceVersion)return new(HttpStatusCode.Conflict);if(body?["action"]?.ToString()=="work"&&body?["itemId"]?.ToString()!=WorkId.ToString())return new(HttpStatusCode.Conflict);if(body?["action"]?.ToString()=="configure"&&(subject!="admin"||body?["personId"]?.ToString()!="aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"))return new(HttpStatusCode.Conflict);MaintenanceVersion++;}
        MaintenanceWrites.Add((path,body?.DeepClone().AsObject()));
        if(LoseMaintenanceResponse){LoseMaintenanceResponse=false;throw new HttpRequestException("Synthetic committed response lost");}
        if(path.EndsWith("reset-password",StringComparison.Ordinal))return Json(new{userId="target",resetCode="SYNTHETIC-ONE-TIME-CODE",message="仅供隔离测试"});
        return Json(new{message="后端已处理",version=MaintenanceVersion});
    }
}
