using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using eShop.StoreCommerce;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.Services.Commerce;

public static class RentalSimulationTerms
{
    public const int GraceMinutes=30;
    public const int LateHourRateCents=3000;
    public const int DemonstratedRepairCents=12000;
    public const string Handover="交付：2026 年 12 月 8 日 10:00 · 示例门店交接区\n归还：2026 年 12 月 10 日 10:00 · 示例门店交接区";
    public const string Supplement="押金退还：双方确认归还验收，或争议复核完成后，24 小时内按原押金付款渠道发起退款。到账以渠道回执为准。\n"
        +"逾期：归还时间超过约定后，先给予 30 分钟宽限。超出宽限的时间每开始 1 小时计 30 元。\n"
        +"损坏或缺件：对照双方确认的交出、归还清单和状态证据。正常磨损不扣款。新增损坏以核实的合理维修费用或缺件凭据为准。\n"
        +"有异议时先冻结押金，双方提交凭据，由复核员逐项核定。扣除已确认的费用后，余额原路退回，超出押金部分另行确认，平台不自动补扣。";
    internal static readonly DateTimeOffset Pickup=new(2026,12,8,10,0,0,TimeSpan.FromHours(8));
    internal static readonly DateTimeOffset Due=new(2026,12,10,10,0,0,TimeSpan.FromHours(8));
    internal static int CalculateLateFee(DateTimeOffset returned)=>
        (int)Math.Ceiling(Math.Max(0,(returned-Due).TotalMinutes-GraceMinutes)/60)*LateHourRateCents;
}

internal enum RentalSimulationStage {Signed,Paid,Delivered,Returned,InReview,RefundPending,Closed,Handover,AwaitingPayment,PaymentFailed}
internal enum RentalSimulationAction {Pay,Deliver,ReturnNormally,ReturnWithIssue,AcceptReturn,OpenReview,ResolveReview,AcknowledgeRefund}

internal sealed record RentalSimulationAgreement(Guid DraftKey,string Title,string Version,string Text,int RentCents,int DepositCents);
internal sealed record RentalSimulationSignature(string NoticeVersion,string NoticeRead,string? SeparateConsent,string Method,string Verified,string Signed);
internal sealed record RentalPreviewSnapshot(int ShopId, ListingEditDraft Draft, ListingServiceAgreement Agreement);
internal sealed record RentalSimulationReceipt(string Number,string Type,DateTimeOffset RecordedAt,string Detail,
    int? AmountCents=null,string? RelatedReceipt=null,DateTimeOffset? BusinessTime=null,string? Actor=null,Guid? ChecklistId=null);
internal sealed record RentalSimulationOrder(Guid Key,int ShopId,string Owner,RentalSimulationAgreement Agreement,
    RentalSimulationStage Stage,RentalSimulationReceipt[] Receipts,bool ReturnedWithIssue=false)
{
    public string Number=>"SIM-RENT-"+Key.ToString("N")[..12].ToUpperInvariant();
    public RentalParticipants? Participants {get;init;}
    public RentalChecklist? HandoverChecklist {get;init;}
    public RentalChecklist? ReturnChecklist {get;init;}
    public RentalRejection[] Rejections {get;init;}=[];
    public long PersistenceVersion {get;init;}
    public RentalSandboxPayment? SandboxPayment {get;init;}
    public RentalSandboxRefund? SandboxRefund {get;init;}
    public RentalCancellation? Cancellation {get;init;}
}

internal sealed partial class RentalSimulationStore
{
    private static readonly SemaphoreSlim Gate=new(1,1);
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){WriteIndented=true,Converters={new JsonStringEnumConverter()}};
    private readonly string root;
    private readonly string? samplePath;
    public Guid DraftKey {get;}

    private RentalSimulationStore(string root,Guid draftKey,RentalParticipants? accounts,RentalSandboxOptions? sandbox,string? samplePath)
    {this.root=root;DraftKey=draftKey;Accounts=accounts;Sandbox=sandbox;this.samplePath=samplePath;}

    public static RentalSimulationStore? Open(IConfiguration configuration,IWebHostEnvironment environment)
    {
        var location=configuration["ServiceAgreementPreview:RentalReceiptDirectory"];
        if(!environment.IsDevelopment()||string.IsNullOrWhiteSpace(location)||!Path.IsPathFullyQualified(location)
            ||!Guid.TryParse(configuration["ServiceAgreementPreview:SigningSimulationDraft"],out var draftKey))return null;
        var roles=configuration.GetSection("ServiceAgreementPreview:RentalAccounts");
        var accounts=RentalParticipants.Load(roles);
        if(roles.Exists()&&accounts is null)return null;
        var sandboxConfig=configuration.GetSection("ServiceAgreementPreview:RentalSandbox");
        var sandbox=sandboxConfig.Exists()?RentalSandboxOptions.Load(sandboxConfig,environment):null;
        if(sandboxConfig.Exists()&&(accounts is null||sandbox is null))return null;
        if(sandbox?.AccountingEnabled==true&&accounts?.PlatformWitnessRequired!=true)return null;
        var samplePath=configuration["ServiceAgreementPreview:RentalSampleSnapshotPath"];
        if(string.IsNullOrWhiteSpace(samplePath))samplePath=null;
        if(samplePath is not null&&(accounts is null||!Path.IsPathFullyQualified(samplePath)))return null;
        return new(Path.GetFullPath(location),draftKey,accounts,sandbox,samplePath);
    }

    public async Task<RentalPreviewSnapshot?> ReadSampleAsync(int shopId, Guid draftKey, string subject, CancellationToken ct)
    {
        if (samplePath is null || Accounts is not { } accounts || accounts.Customer != subject)
            return null;
        if (shopId != accounts.ShopId || draftKey != DraftKey)
            throw new WebWorkspaceException(HttpStatusCode.NotFound, "未找到租赁商品样例。");

        try
        {
            await using var file = File.OpenRead(samplePath);
            if (file.Length > 256 * 1024)
                throw new JsonException("Rental sample exceeds the configured size limit.");
            var snapshot = await JsonSerializer.DeserializeAsync<RentalPreviewSnapshot>(file, Json, ct);
            if (snapshot is not { Draft.Template: { Code: "S25", Agreement: not null }, Agreement: not null }
                || snapshot.ShopId != shopId || snapshot.Draft.DraftKey != draftKey
                || snapshot.Draft.TemplateCode != "S25" || snapshot.Draft.TemplateVersion != snapshot.Draft.Template.Version)
                throw new JsonException("Rental sample does not match the configured listing.");
            return snapshot;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new WebWorkspaceException(HttpStatusCode.ServiceUnavailable, "暂时无法读取隔离租赁样例。");
        }
    }

    public async Task<RentalSimulationOrder> CreateAsync(Guid key,int shopId,string owner,RentalSimulationAgreement agreement,
        RentalSimulationSignature signature,CancellationToken ct)
    {
        if(key==Guid.Empty||agreement.DraftKey!=DraftKey||agreement.RentCents<=0||agreement.DepositCents<=0
            ||!agreement.Text.Contains(RentalSimulationTerms.Supplement,StringComparison.Ordinal)
            ||string.IsNullOrWhiteSpace(signature.NoticeRead)||string.IsNullOrWhiteSpace(signature.Verified)||string.IsNullOrWhiteSpace(signature.Signed))
            throw Rejected("模拟协议、金额或签署记录不完整。");
        if(Accounts is {} accounts&&(owner!=accounts.Customer||shopId!=accounts.ShopId))
            throw Forbidden("只有本单客户能创建这笔模拟订单。");
        await Gate.WaitAsync(ct);
        try
        {
            var prior=await ReadAsync(key,ct);
            if(prior is not null)return RequireOwner(prior,shopId,owner);
            var order=new RentalSimulationOrder(key,shopId,owner,agreement,RentalSimulationStage.Signed,[]){Participants=Accounts};
            if(Sandbox is {} sandbox)order=order with {SandboxPayment=new(null,DateTimeOffset.UtcNow.AddHours(1),null,null,null,null,sandbox.AlipayTest)};
            order=order with {Receipts=[
                Receipt(order,"告知","留存说明已读："+signature.NoticeVersion+" · "+signature.NoticeRead,actor:owner),
                Receipt(order,"单独同意",signature.SeparateConsent is null?"本次使用手机号核验，无刷脸同意。":"刷脸模拟单独同意 · "+signature.SeparateConsent,actor:owner),
                Receipt(order,"实名核验",signature.Method+" · "+signature.Verified,actor:owner),
                Receipt(order,"签署","租赁约定 "+agreement.Version+" · "+signature.Signed,actor:owner)
            ]};
            await WriteAsync(order,ct);
            return order;
        }
        finally{Gate.Release();}
    }

    public async Task<RentalSimulationOrder> GetAsync(Guid key,int shopId,string owner,CancellationToken ct)=>
        RequireOwner(await ReadAsync(key,ct),shopId,owner);

    public async Task<RentalSimulationOrder> ApplyAsync(Guid key,int shopId,string owner,int expectedReceipts,RentalSimulationAction action,CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var order=await GetAsync(key,shopId,owner,ct);
            if(order.Participants is not null)throw Forbidden("本单需要按客户、商家和复核员权限办理。");
            if(order.Receipts.Length!=expectedReceipts)throw Rejected("订单已经更新，请按最新状态办理。");
            order=action switch
            {
                RentalSimulationAction.Pay when order.Stage==RentalSimulationStage.Signed=>Move(order,RentalSimulationStage.Paid,
                    Receipt(order,"租金付款","模拟渠道成功回执 · 租金独立入账",order.Agreement.RentCents),
                    Receipt(order,"押金付款","模拟渠道成功回执 · 押金单列保管",order.Agreement.DepositCents)),
                RentalSimulationAction.Deliver when order.Stage==RentalSimulationStage.Paid=>Move(order,RentalSimulationStage.Delivered,
                    Receipt(order,"交付交接","双方确认 A-001 通电正常；麦克风 2 支、电源线 1 根。交付照片凭据：交付-A001（模拟）。",at:RentalSimulationTerms.Pickup)),
                RentalSimulationAction.ReturnNormally when order.Stage==RentalSimulationStage.Delivered=>RecordReturn(order,false),
                RentalSimulationAction.ReturnWithIssue when order.Stage==RentalSimulationStage.Delivered=>RecordReturn(order,true),
                RentalSimulationAction.AcceptReturn when order.Stage==RentalSimulationStage.Returned&&!order.ReturnedWithIssue=>
                    RequestRefund(Move(order,RentalSimulationStage.Returned,Receipt(order,"归还验收","双方核对同一份归还记录。配件齐全、功能正常，无逾期、损坏或异议。")),0,0),
                RentalSimulationAction.OpenReview when order.Stage==RentalSimulationStage.Returned&&order.ReturnedWithIssue=>Move(order,RentalSimulationStage.InReview,
                    Receipt(order,"争议受理","客户对损坏及费用提出异议。押金冻结，复核前无退款申请或扣费。异议凭据：异议-A001（模拟）。")),
                RentalSimulationAction.ResolveReview when order.Stage==RentalSimulationStage.InReview=>Resolve(order),
                RentalSimulationAction.AcknowledgeRefund when order.Stage==RentalSimulationStage.RefundPending=>AcknowledgeRefund(order),
                _=>throw Rejected("当前状态不允许办理此步骤。")
            };
            await WriteAsync(order,ct);
            return order;
        }
        finally{Gate.Release();}
    }

    private static RentalSimulationOrder RecordReturn(RentalSimulationOrder order,bool disputed)=>Move(order with {ReturnedWithIssue=disputed},
        RentalSimulationStage.Returned,Receipt(order,"归还登记",disputed
            ?"A-001 配件齐全；归还图片显示端口破裂，商家提出维修申请，客户对新增损坏及费用有异议。归还凭据：归还-A001-异议（模拟）。"
            :"A-001 通电正常；麦克风 2 支、电源线 1 根均归还，无新增损坏。归还照片及签字凭据：归还-A001-正常（模拟）。",
            at:disputed?RentalSimulationTerms.Due.AddMinutes(90):RentalSimulationTerms.Due.AddMinutes(-15)));

    private static RentalSimulationOrder Resolve(RentalSimulationOrder order)
    {
        var returned=order.Receipts.Single(r=>r.Type=="归还登记");
        var late=RentalSimulationTerms.CalculateLateFee(returned.BusinessTime!.Value);
        var comparison=Receipt(order,"复核依据","模拟复核员核对交出与归还照片、双方说明及维修凭据：维修单-A001-120（模拟）。确认是新增端口损坏，维修费 ¥120；实还超时 90 分钟，扣除 30 分钟宽限，计费 1 小时。",
            related:returned.Number);
        var decision=Receipt(order,"复核决定","确认逾期费 ¥30、维修费 ¥120。仅从本笔押金分项扣除，租金付款独立保留。",late+RentalSimulationTerms.DemonstratedRepairCents,comparison.Number);
        return RequestRefund(Move(order,RentalSimulationStage.InReview,comparison,decision),late,RentalSimulationTerms.DemonstratedRepairCents);
    }

    private static RentalSimulationOrder RequestRefund(RentalSimulationOrder order,int late,int damage,string? actor=null)
    {
        var payment=order.Receipts.Single(r=>r.Type=="押金付款");
        var amount=Math.Max(0,order.Agreement.DepositCents-late-damage);
        if(order.SandboxPayment is not null)
        {
            var original=order.SandboxPayment.PaymentId??throw Rejected("缺少沙箱原付款凭据。");
            var checklist=order.ReturnChecklist?.Id??throw Rejected("缺少归还清单。");
            if(amount<=0)throw Rejected("此演示只办理存在可退余额的押金订单。");
            order=order with {SandboxRefund=new(Guid.NewGuid(),original,checklist,amount,null,null,LateFeeCents:late,RepairFeeCents:damage)};
        }
        var channel=order.SandboxPayment is null?"模拟渠道":order.SandboxPayment.AlipayTest?"支付宝协议测试查询":"沙箱渠道";
        return Move(order,RentalSimulationStage.RefundPending,Receipt(order,"原路退款申请",
            $"在归还验收或复核完成后发起。逾期 ¥{late/100m:0.00}，损坏 ¥{damage/100m:0.00}，余额按原押金付款渠道退回，等待{channel}回执。",amount,payment.Number,actor:actor));
    }

    private static RentalSimulationOrder AcknowledgeRefund(RentalSimulationOrder order,string? actor=null)
    {
        var request=order.Receipts.Single(r=>r.Type=="原路退款申请");
        return Move(order,RentalSimulationStage.Closed,Receipt(order,"原路退款到账",
            $"模拟渠道确认到账。退款申请 {request.Number}，原押金付款 {request.RelatedReceipt}。",request.AmountCents,request.RelatedReceipt,actor:actor));
    }

    private static RentalSimulationOrder Move(RentalSimulationOrder order,RentalSimulationStage stage,params RentalSimulationReceipt[] receipts)=>
        order with {Stage=stage,Receipts=[..order.Receipts,..receipts]};

    private static RentalSimulationReceipt Receipt(RentalSimulationOrder order,string type,string detail,int? amount=null,string? related=null,
        DateTimeOffset? at=null,string? actor=null,Guid? checklist=null)=>
        new(order.Number+"-"+Guid.NewGuid().ToString("N")[..8],type,DateTimeOffset.UtcNow,detail,amount,related,at,actor,checklist);

    private static RentalSimulationOrder RequireOwner(RentalSimulationOrder? order,int shopId,string owner)=>
        order is not null&&order.ShopId==shopId&&order.Owner==owner?order:throw new WebWorkspaceException(HttpStatusCode.NotFound,"未找到本次模拟订单。");

    private static WebWorkspaceException Rejected(string message)=>new(HttpStatusCode.Conflict,message);
    private string OrderPath(Guid key)=>Path.Combine(root,$"{key:D}.json");

    private async Task<RentalSimulationOrder?> ReadAsync(Guid key,CancellationToken ct)
    {
        if(Sandbox is {} sandbox)return await sandbox.Persistence.ReadAsync(key,Json,ct);
        var path=OrderPath(key);
        return File.Exists(path)?JsonSerializer.Deserialize<RentalSimulationOrder>(await File.ReadAllTextAsync(path,ct),Json):null;
    }

    private async Task WriteAsync(RentalSimulationOrder order,CancellationToken ct,RentalEvidence? evidence=null)
    {
        if(Sandbox is {} sandbox)
        {
            if(!await sandbox.Persistence.WriteAsync(order,evidence,Json,ct))throw Rejected("订单已更新，请刷新后重试。");
            return;
        }
        Directory.CreateDirectory(root);
        var path=OrderPath(order.Key);
        var temporary=path+".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary,JsonSerializer.Serialize(order,Json),ct);
            File.Move(temporary,path,true);
        }
        finally{File.Delete(temporary);}
    }
}
