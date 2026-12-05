using System.Net;
using System.Security.Cryptography;
using System.Text;
using eShop.WebApp.Services.Workspace;
using eShop.Chat;

namespace eShop.WebApp.Services.Commerce;

internal enum RentalRole {Customer,Merchant,Reviewer}
internal enum RentalParticipantAction
{
    Pay,OpenHandover,OpenReturn,OpenIssueReturn,UploadEvidence,ConfirmChecklist,RaiseDispute,
    UploadRepairEvidence,ResolveReview,ResolveWithoutRepair,AcknowledgeRefund,RetrySandbox,
    OpenCancellationWitness,ConfirmCancellationWitness,PrepareCancellationAgreement,ConfirmCancellationAgreement,DeclineCancellation,
    ResolveWitnessedReturn,UseOrderWitness
}

internal sealed record RentalParticipants(int ShopId,string Customer,string Merchant,string Reviewer,Guid? CaptainDistrictId=null,
    bool PlatformWitnessRequired=false)
{
    public static RentalParticipants? Load(IConfiguration section)
    {
        var subjects=new[]{section["Customer"],section["Merchant"],section["Reviewer"]};
        if(!int.TryParse(section["ShopId"],out var shopId)||shopId<=0||subjects.Any(string.IsNullOrWhiteSpace)
            ||subjects.Distinct(StringComparer.Ordinal).Count()!=subjects.Length)return null;
        var district=section["CaptainDistrictId"];
        if(district is null)return new(shopId,subjects[0]!,subjects[1]!,subjects[2]!);
        return Guid.TryParse(district,out var id)&&id!=Guid.Empty
            ?new(shopId,subjects[0]!,subjects[1]!,subjects[2]!,id,section.GetValue<bool>("PlatformWitnessRequired")):null;
    }

    public RentalRole? Role(string subject)=>subject==Customer?RentalRole.Customer:
        subject==Merchant?RentalRole.Merchant:subject==Reviewer?RentalRole.Reviewer:null;
}

internal sealed record RentalActor(string Subject,RentalRole Role)
{
    public static async Task<RentalActor> ReadAsync(RentalParticipants accounts,HttpContext http,
        WebStoreContext context,WebWorkspaceContext workspace,WebStoreClient client)
    {
        var subject=context.Account().Subject;
        if(accounts.Role(subject) is not {} role)throw RentalSimulationStore.MissingOrder();
        if(role==RentalRole.Reviewer)
        {
            if(accounts.CaptainDistrictId is {} district)
            {
                var supervision=await client.CommunityMapRulesAsync();
                if(supervision.Actor is not {Admin:false} captain||captain.Id==Guid.Empty
                    ||!supervision.Districts.Any(d=>d.Id==district&&d.Active&&d.CaptainId==captain.Id&&d.Shops.Contains(accounts.ShopId)))
                    throw RentalSimulationStore.MissingOrder();
            }
            else if(!http.User.IsInRole("PlatformAdministrators"))throw RentalSimulationStore.MissingOrder();
        }
        if(role==RentalRole.Merchant)
        {
            var shop=(await workspace.GetAsync()).OperationShop;
            if(shop is not {CanManage:true,Role:"Owner"}||shop.Id!=accounts.ShopId)
                throw RentalSimulationStore.MissingOrder();
        }
        return new(subject,role);
    }
}

internal sealed record RentalEvidence(Guid Id,string Actor,string FileName,string MediaType,string Sha256,byte[] Bytes,bool Repair)
{
    public const int Limit=64*1024;

    public static async Task<RentalEvidence?> ReadAsync(IFormFile? file,string actor,bool repair,CancellationToken ct)
    {
        if(file is null||file.Length is <=0 or >Limit)return null;
        var name=Path.GetFileName(file.FileName.Replace('\\','/'));
        if(name.Length is 0 or >100||name.Any(char.IsControl))return null;
        using var stream=new MemoryStream();
        await file.CopyToAsync(stream,ct);
        var bytes=stream.ToArray();
        var type=Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".png" when bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10})=>"image/png",
            ".jpg" or ".jpeg" when bytes.AsSpan().StartsWith(new byte[]{255,216,255})=>"image/jpeg",
            ".txt" when IsText(bytes)=>"text/plain",
            _=>null
        };
        return type is null?null:new(Guid.NewGuid(),actor,name,type,Convert.ToHexString(SHA256.HashData(bytes)),bytes,repair);
    }

    private static bool IsText(byte[] bytes)
    {
        try{return new UTF8Encoding(false,true).GetString(bytes).All(c=>!char.IsControl(c)||c is '\r' or '\n' or '\t');}
        catch(DecoderFallbackException){return false;}
    }
}

internal sealed record RentalChecklist(Guid Id,string Title,string Facts,DateTimeOffset BusinessTime,
    RentalEvidence[] Evidence,string[] ConfirmedBy)
{
    public bool HasEvidence(string subject)=>Evidence.Any(e=>!e.Repair&&e.Actor==subject);
    public bool HasBothEvidence(RentalParticipants parties)=>HasEvidence(parties.Customer)&&HasEvidence(parties.Merchant);
    public bool HasBothConfirmations(RentalParticipants parties)=>ConfirmedBy.Contains(parties.Customer)&&ConfirmedBy.Contains(parties.Merchant);
}

internal sealed record RentalRejection(DateTimeOffset At,string Actor,RentalParticipantAction Action,int Status,string Reason);

internal sealed partial class RentalSimulationStore
{
    public RentalParticipants? Accounts {get;}

    internal static WebWorkspaceException MissingOrder()=>new(HttpStatusCode.NotFound,"未找到本次模拟订单。");
    private static WebWorkspaceException Forbidden(string reason)=>new(HttpStatusCode.Forbidden,reason);

    public async Task<RentalSimulationOrder> GetParticipantOrderAsync(Guid key,RentalActor actor,CancellationToken ct)
    {
        var order=await ReadAsync(key,ct);
        if(order is null||Accounts is null||order.Participants!=Accounts||order.ShopId!=Accounts.ShopId
           ||order.Agreement.DraftKey!=DraftKey||Accounts.Role(actor.Subject)!=actor.Role)
            throw MissingOrder();
        return order;
    }

    public async Task<RentalSimulationOrder> ApplyParticipantAsync(Guid key,RentalActor actor,int revision,
        RentalParticipantAction action,Guid? checklistId,RentalEvidence? evidence,string reason,CancellationToken ct,
        OrderWitnessProof? proof=null)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var order=await GetParticipantOrderAsync(key,actor,ct);
            RentalSimulationOrder updated;
            try
            {
                if(Sandbox is {} sandbox&&order.SandboxPayment?.AlipayTest!=sandbox.AlipayTest)
                    throw Rejected("订单付款方式与当前隔离通道不符。");
                if(!Authorized(actor.Role,action))throw Forbidden("当前账号无权执行此操作。");
                if(order.Receipts.Length!=revision)throw Rejected("订单已更新，请刷新后核对清单。");
                var storedEvidence=Sandbox is not null&&evidence is not null?evidence with {Bytes=[]}:evidence;
                if(action==RentalParticipantAction.ConfirmCancellationWitness&&order.Cancellation is {} cancellation
                    &&cancellation.WitnessConfirmedBy.Length==1&&!cancellation.WitnessConfirmedBy.Contains(actor.Subject)
                    &&CanNegotiate(order))
                {
                    evidence=cancellation.CreateEvidence(order);
                    storedEvidence=evidence with {Bytes=[]};
                }
                updated=ApplyParticipant(order,actor,action,checklistId,storedEvidence,reason.Trim(),proof);
            }
            catch(WebWorkspaceException e)
            {
                var rejected=new RentalRejection(DateTimeOffset.UtcNow,actor.Subject,action,(int)e.Status,e.Message);
                await WriteAsync(order with {Rejections=[..order.Rejections.TakeLast(39),rejected]},ct);
                throw;
            }
            if(!ReferenceEquals(order,updated))await WriteAsync(updated,ct,evidence);
            return updated;
        }
        finally{Gate.Release();}
    }

    private static bool Authorized(RentalRole role,RentalParticipantAction action)=>action switch
    {
        RentalParticipantAction.Pay=>role==RentalRole.Customer,
        RentalParticipantAction.OpenHandover or RentalParticipantAction.OpenReturn
            or RentalParticipantAction.OpenIssueReturn or RentalParticipantAction.UploadRepairEvidence=>role==RentalRole.Merchant,
        RentalParticipantAction.ResolveReview or RentalParticipantAction.ResolveWithoutRepair
            or RentalParticipantAction.AcknowledgeRefund or RentalParticipantAction.ResolveWitnessedReturn=>role==RentalRole.Reviewer,
        RentalParticipantAction.RetrySandbox=>true,
        RentalParticipantAction.UploadEvidence or RentalParticipantAction.ConfirmChecklist
            or RentalParticipantAction.RaiseDispute or RentalParticipantAction.OpenCancellationWitness
            or RentalParticipantAction.ConfirmCancellationWitness or RentalParticipantAction.PrepareCancellationAgreement
            or RentalParticipantAction.ConfirmCancellationAgreement or RentalParticipantAction.DeclineCancellation
            or RentalParticipantAction.UseOrderWitness
                =>role is RentalRole.Customer or RentalRole.Merchant,
        _=>false
    };

    private static RentalSimulationOrder ApplyParticipant(RentalSimulationOrder order,RentalActor actor,
        RentalParticipantAction action,Guid? checklistId,RentalEvidence? evidence,string reason,OrderWitnessProof? proof)
    {
        var subject=actor.Subject;
        return action switch
        {
            RentalParticipantAction.Pay when order.Stage==RentalSimulationStage.Signed&&order.SandboxPayment is not null
                =>Move(order,RentalSimulationStage.AwaitingPayment,Receipt(order,"沙箱付款请求",
                    order.SandboxPayment.AlipayTest?"等待支付宝协议测试应答。":"等待支付沙箱签名回执。",actor:subject)),
            RentalParticipantAction.Pay when order.Stage==RentalSimulationStage.Signed=>Move(order,RentalSimulationStage.Paid,
                Receipt(order,"租金付款","模拟渠道成功回执 · 租金独立入账",order.Agreement.RentCents,actor:subject),
                Receipt(order,"押金付款","模拟渠道成功回执 · 押金单列保管",order.Agreement.DepositCents,actor:subject)),
            RentalParticipantAction.OpenHandover when order.Stage==RentalSimulationStage.Paid
                &&order.Cancellation is null or {Declined:true}=>OpenChecklist(order,subject,false,false),
            RentalParticipantAction.OpenCancellationWitness or RentalParticipantAction.ConfirmCancellationWitness
                or RentalParticipantAction.PrepareCancellationAgreement or RentalParticipantAction.ConfirmCancellationAgreement
                or RentalParticipantAction.DeclineCancellation when CanNegotiate(order)
                =>ApplyCancellation(order,subject,action,checklistId,evidence,reason),
            RentalParticipantAction.OpenReturn when order.Stage==RentalSimulationStage.Delivered=>OpenChecklist(order,subject,true,false),
            RentalParticipantAction.OpenIssueReturn when order.Stage==RentalSimulationStage.Delivered=>OpenChecklist(order,subject,true,true),
            RentalParticipantAction.UploadEvidence or RentalParticipantAction.UploadRepairEvidence
                =>Upload(order,subject,CurrentChecklist(order,checklistId),evidence,action==RentalParticipantAction.UploadRepairEvidence),
            RentalParticipantAction.ConfirmChecklist=>Confirm(order,subject,CurrentChecklist(order,checklistId)),
            RentalParticipantAction.RaiseDispute when order.Stage==RentalSimulationStage.Returned
                =>RaiseDispute(order,subject,CurrentChecklist(order,checklistId),reason),
            RentalParticipantAction.ResolveWitnessedReturn when order.Stage==RentalSimulationStage.InReview
                =>ResolveWitnessedReturn(order,subject,checklistId,reason),
            RentalParticipantAction.UseOrderWitness when OrderWitnessScopeFor(order) is not null && proof is not null
                =>UseOrderWitness(order,subject,proof),
            RentalParticipantAction.ResolveReview or RentalParticipantAction.ResolveWithoutRepair when order.Stage==RentalSimulationStage.InReview
                &&OrderWitnessScopeFor(order) is null &&order.Cancellation is not {ReturnSettlement:true,Declined:false}
                =>Decide(order,subject,CurrentChecklist(order,checklistId),reason,action==RentalParticipantAction.ResolveReview),
            RentalParticipantAction.AcknowledgeRefund when order.Stage==RentalSimulationStage.RefundPending&&order.SandboxPayment is null
                =>AcknowledgeRefund(order,subject),
            RentalParticipantAction.RetrySandbox when order.SandboxPayment is not null&&
                (order.Stage==RentalSimulationStage.AwaitingPayment&&actor.Role==RentalRole.Customer
                    ||order.Stage==RentalSimulationStage.RefundPending&&actor.Role==RentalRole.Reviewer
                    ||order.Stage==RentalSimulationStage.Closed&&order.SandboxPayment.AlipayTest&&actor.Role==RentalRole.Reviewer)=>order,
            _=>throw Rejected("当前状态不允许办理此步骤。")
        };
    }

    private static RentalSimulationOrder OpenChecklist(RentalSimulationOrder order,string actor,bool returning,bool issue)
    {
        var time=returning?RentalSimulationTerms.Due.AddMinutes(issue?90:-15):RentalSimulationTerms.Pickup;
        var facts="A-001 音响 1 台，麦克风 2 支，电源线 1 根。"+
            (issue?"商家报告输入端口破裂，新增损坏及费用待核实。":"清点齐全，通电正常，外观无新增异常。");
        var checklist=new RentalChecklist(Guid.NewGuid(),returning?"归还清单":"交付清单",facts,time,[],[]);
        var opened=returning?order with {ReturnChecklist=checklist,ReturnedWithIssue=issue}:order with {HandoverChecklist=checklist};
        return Move(opened,returning?RentalSimulationStage.Returned:RentalSimulationStage.Handover,
            Receipt(order,checklist.Title,facts,at:time,actor:actor,checklist:checklist.Id));
    }

    private static RentalChecklist CurrentChecklist(RentalSimulationOrder order,Guid? id)
    {
        var current=order.Stage switch
        {
            RentalSimulationStage.Handover=>order.HandoverChecklist,
            RentalSimulationStage.Returned or RentalSimulationStage.InReview=>order.ReturnChecklist,
            _=>null
        };
        return current is not null&&current.Id==id?current:throw Rejected("清单不再可办理，或版本与当前清单不符。");
    }

    private static RentalSimulationOrder Upload(RentalSimulationOrder order,string actor,RentalChecklist checklist,RentalEvidence? evidence,bool repair)
    {
        if(repair&&(order.Stage!=RentalSimulationStage.InReview||!order.ReturnedWithIssue))
            throw Rejected("受理损坏争议后方可提交维修凭据。");
        if(evidence is null||evidence.Actor!=actor||evidence.Repair!=repair)
            throw new WebWorkspaceException(HttpStatusCode.BadRequest,"请选择 64 KB 内的 PNG、JPEG 或 UTF-8 文本凭据。");
        if(checklist.Evidence.Any(e=>e.Actor==actor&&e.Repair==repair))
            throw Rejected("本账号已提交此类凭据。");
        var updated=checklist with {Evidence=[..checklist.Evidence,evidence]};
        return Move(SetChecklist(order,updated),order.Stage,
            Receipt(order,repair?"维修凭据上传":"交接凭据上传",
                $"{evidence.FileName} · SHA-256 {evidence.Sha256} · 附件 {evidence.Id:D}",actor:actor,checklist:checklist.Id));
    }

    private static RentalSimulationOrder Confirm(RentalSimulationOrder order,string actor,RentalChecklist checklist)
    {
        if(!checklist.HasBothEvidence(order.Participants!))throw Rejected("双方均上传凭据后才能确认清单。");
        if(checklist.ConfirmedBy.Contains(actor))throw Rejected("本账号已确认此份清单，仍须另一方独立确认。");
        var updated=checklist with {ConfirmedBy=[..checklist.ConfirmedBy,actor]};
        order=Move(SetChecklist(order,updated),order.Stage,
            Receipt(order,"清单个人确认","确认本版清单及附件；如有争议，保留对损坏和费用的异议。",actor:actor,checklist:checklist.Id));
        if(!updated.HasBothConfirmations(order.Participants!))return order;
        if(order.Stage==RentalSimulationStage.Handover)
            return Move(order,RentalSimulationStage.Delivered,Receipt(order,"交付完成","客户与商家已确认同一份交付清单。",
                actor:"system",checklist:checklist.Id,at:checklist.BusinessTime));
        if(order.Stage==RentalSimulationStage.InReview||order.ReturnedWithIssue)
            return Move(order,order.Stage,Receipt(order,"归还清单双方确认","仅确认共同查验的清单，押金等待复核。",
                actor:"system",checklist:checklist.Id,at:checklist.BusinessTime));
        return RequestRefund(Move(order,order.Stage,Receipt(order,"归还验收","双方确认同一版归还清单，验收通过。",
            actor:"system",checklist:checklist.Id,at:checklist.BusinessTime)),0,0,"system");
    }

    private static RentalSimulationOrder RaiseDispute(RentalSimulationOrder order,string actor,RentalChecklist checklist,string reason)
    {
        RequireReason(reason);
        return Move(order,RentalSimulationStage.InReview,Receipt(order,"争议受理并冻结押金",reason,
            order.Agreement.DepositCents,actor:actor,checklist:checklist.Id));
    }

    private static RentalSimulationOrder Decide(RentalSimulationOrder order,string actor,RentalChecklist checklist,string reason,bool approveRepair)
    {
        RequireReason(reason);
        if(!checklist.HasBothEvidence(order.Participants!))
            throw Rejected("请先查验双方上传的归还凭据，再提交本次模拟复核。");
        var repair=checklist.Evidence.SingleOrDefault(e=>e.Repair);
        if(approveRepair&&(!order.ReturnedWithIssue||repair is null))throw Rejected("认可维修费前须查验本单维修凭据。");
        var late=RentalSimulationTerms.CalculateLateFee(checklist.BusinessTime);
        var damage=approveRepair?RentalSimulationTerms.DemonstratedRepairCents:0;
        var assessed=Receipt(order,"复核决定",
            $"{reason} · 已核对交付清单 {order.HandoverChecklist!.Id:D}、归还清单 {checklist.Id:D}。"+
            (checklist.HasBothConfirmations(order.Participants!)?"双方已确认归还清单。":"归还清单确认不全，由平台依据双方凭据作出复核决定。")+
            $"逾期费 ¥{late/100m:0.00}，维修费 ¥{damage/100m:0.00}。"+
            (approveRepair?$"维修附件 {repair!.Id:D}。":"维修费未获认可。"),
            Math.Min(order.Agreement.DepositCents,late+damage),actor:actor,checklist:checklist.Id);
        return RequestRefund(Move(order,order.Stage,assessed),late,damage,"system");
    }

    private static RentalSimulationOrder SetChecklist(RentalSimulationOrder order,RentalChecklist checklist)=>
        order.Stage==RentalSimulationStage.Handover?order with {HandoverChecklist=checklist}:order with {ReturnChecklist=checklist};

    private static void RequireReason(string reason)
    {
        if(reason.Length is 0 or >500)throw new WebWorkspaceException(HttpStatusCode.BadRequest,"请填写 1 至 500 字的处理说明。");
    }
}
