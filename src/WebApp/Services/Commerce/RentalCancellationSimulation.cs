using System.Security.Cryptography;
using System.Text;
using eShop.Chat;

namespace eShop.WebApp.Services.Commerce;

internal sealed record RentalCancellation(Guid WitnessId,string[] WitnessConfirmedBy,string WitnessSha256="",RentalEvidence? Evidence=null,
    Guid? AgreementId=null,string? AgreementText=null,string[]? AgreementConfirmedBy=null,bool Declined=false,
    bool ReturnSettlement=false,string? AgreementSha256=null,OrderWitnessProof? PlatformProof=null)
{
    public static string[] Chat(RentalSimulationOrder order)=>
        order.Cancellation?.ReturnSettlement==true||order.Stage==RentalSimulationStage.InReview
        ?
        [
            "商家 · 音响已归还。我接受从押金扣 30 元逾期费和 120 元维修费，其余押金原路退回。请团长复核后办理。",
            $"客户 · 同意租金维持原约。我确认按上述扣减退还押金 ¥{Math.Max(0,order.Agreement.DepositCents-15000)/100m:0.00}，复核前保持冻结。"
        ]:
    [
        "商家 · 音响设备故障，无法按约交付。设备尚未交出，建议取消订单并全额退还租金和押金。",
        $"客户 · 同意取消，请将租金 ¥{order.Agreement.RentCents/100m:0.00} 和押金 ¥{order.Agreement.DepositCents/100m:0.00} 退回本单原付款渠道。"
    ];

    public RentalEvidence CreateEvidence(RentalSimulationOrder order)
    {
        var participants=order.Participants!;
        var bytes=Encoding.UTF8.GetBytes(string.Join("\n",[
            "音响租用私聊片段（合成测试数据）",order.Number,$"片段 {WitnessId:D}",
            $"模拟会话双方：{participants.Merchant}、{participants.Customer}",..Chat(order)]));
        return new(WitnessId,"system","私聊片段见证.txt","text/plain",Convert.ToHexString(SHA256.HashData(bytes)),bytes,false);
    }
}

internal sealed partial class RentalSimulationStore
{
    internal static bool CanNegotiate(RentalSimulationOrder order)=>
        order.SandboxPayment is {AlipayTest:true,PaidAt:not null}&&order.Cancellation?.Declined!=true
        &&order.Participants?.PlatformWitnessRequired!=true
        &&(order is {Stage:RentalSimulationStage.Paid,HandoverChecklist:null}
            || order is {Stage:RentalSimulationStage.InReview,ReturnedWithIssue:true,ReturnChecklist:not null,
                Participants.CaptainDistrictId:not null}&&order.Agreement.DepositCents>15000);

    internal static OrderWitnessScope? OrderWitnessScopeFor(RentalSimulationOrder order)=>
        order is {Stage:RentalSimulationStage.InReview,ReturnedWithIssue:true,
            SandboxPayment:{PaymentId:not null,PaidAt:not null},ReturnChecklist:{} checklist,
            Participants:{PlatformWitnessRequired:true,CaptainDistrictId:not null}}
            &&order.Agreement.DepositCents>15000
                ?new("rental-return",order.ShopId,order.Key,checklist.Id):null;

    internal static string WitnessedReturnTerms(RentalSimulationOrder order)=>
        FormattableString.Invariant($"原协议 {order.Agreement.Version}。归还清单 {order.ReturnChecklist!.Id:D}。租金保留，押金 ¥{order.Agreement.DepositCents/100m:0.00} 冻结。双方同意扣除逾期费 ¥30.00 和维修费 ¥120.00，余额 ¥{(order.Agreement.DepositCents-15000)/100m:0.00} 由本辖区团长独立复核通过后原路退回。");

    private static RentalSimulationOrder UseOrderWitness(RentalSimulationOrder order,string actor,OrderWitnessProof proof)
    {
        var parties=order.Participants!;
        var scope=OrderWitnessScopeFor(order);
        var terms=WitnessedReturnTerms(order);
        if(scope!=proof.Order||proof.ContractId is not {} agreement||!proof.MatchesSubjects(parties.Customer,parties.Merchant)
            ||proof.ContractDigest!=WitnessDocument.Digest([OrderWitnessDocument.Create(scope!,proof.ExcerptId,proof.ExcerptDigest,terms)]))
            throw Rejected("双方见证或签署正文与本单归还约定不一致。");
        if(order.Cancellation is {} prior)
        {
            if(prior.PlatformProof==proof)return order;
            throw Rejected("该次冻结已关联双方确认的补充协议。");
        }
        var cancellation=new RentalCancellation(proof.ExcerptId,[parties.Customer,parties.Merchant],proof.ExcerptDigest,
            AgreementId:agreement,AgreementText:terms,AgreementConfirmedBy:[parties.Customer,parties.Merchant],
            ReturnSettlement:true,AgreementSha256:proof.ContractDigest,PlatformProof:proof);
        return Move(order with {Cancellation=cancellation},order.Stage,
            Receipt(order,"订单见证关联",$"片段 {proof.ExcerptId:D} · 补充协议 {agreement:D}。押金仍冻结，等待独立复核。",actor:actor));
    }

    private static RentalSimulationOrder ApplyCancellation(RentalSimulationOrder order,string actor,
        RentalParticipantAction action,Guid? target,RentalEvidence? evidence,string presentedHash)
    {
        var cancellation=order.Cancellation;
        if(action==RentalParticipantAction.OpenCancellationWitness&&cancellation is null)
        {
            var opened=new RentalCancellation(Guid.NewGuid(),[],ReturnSettlement:order.Stage==RentalSimulationStage.InReview);
            opened=opened with {WitnessSha256=opened.CreateEvidence(order).Sha256};
            return Move(order with {Cancellation=opened},order.Stage,
                Receipt(order,"待确认私聊见证",$"待核对片段 {opened.WitnessId:D}。",actor:actor));
        }
        if(cancellation is null)throw Rejected("请先开启模拟协商。");

        return action switch
        {
            RentalParticipantAction.ConfirmCancellationWitness when target==cancellation.WitnessId
                &&(!cancellation.ReturnSettlement||presentedHash==cancellation.WitnessSha256)
                &&!cancellation.WitnessConfirmedBy.Contains(actor)&&cancellation.Evidence is null
                =>ConfirmCancellationWitness(order,cancellation,actor,evidence),
            RentalParticipantAction.PrepareCancellationAgreement when target==cancellation.WitnessId
                &&cancellation.Evidence is not null&&cancellation.AgreementId is null
                =>PrepareCancellationAgreement(order,cancellation,actor),
            RentalParticipantAction.ConfirmCancellationAgreement when target is not null&&target==cancellation.AgreementId
                &&(!cancellation.ReturnSettlement||presentedHash==cancellation.AgreementSha256)
                &&cancellation.AgreementConfirmedBy is {} confirmed&&!confirmed.Contains(actor)
                =>ConfirmCancellationAgreement(order,cancellation,confirmed,actor),
            RentalParticipantAction.DeclineCancellation when target==(cancellation.AgreementId??cancellation.WitnessId)
                &&cancellation.AgreementConfirmedBy?.Length!=2
                =>Move(order with {Cancellation=cancellation with {Declined=true}},order.Stage,
                    Receipt(order,cancellation.ReturnSettlement?"协商未达成":"协商取消未达成",
                        cancellation.ReturnSettlement?"按原协议处理，已冻结的押金等待独立复核。未发起退款。":
                            "继续按原协议办理。未发起退款。",actor:actor)),
            _=>throw Rejected("见证或补充协议版本不符，或当前操作已办理。")
        };
    }

    private static RentalSimulationOrder ConfirmCancellationWitness(RentalSimulationOrder order,RentalCancellation cancellation,
        string actor,RentalEvidence? evidence)
    {
        if(cancellation.CreateEvidence(order).Sha256!=cancellation.WitnessSha256)
            throw Rejected("片段内容已变化，请结束本次协商。");
        var updated=cancellation with {WitnessConfirmedBy=[..cancellation.WitnessConfirmedBy,actor],Evidence=evidence};
        var recorded=Move(order with {Cancellation=updated},order.Stage,
            Receipt(order,"私聊片段个人确认",$"核对同一片段 {cancellation.WitnessId:D} 并同意平台保存。",actor:actor));
        return evidence is null?recorded:Move(recorded,order.Stage,
            Receipt(order,"私聊片段见证完成",$"附件 {evidence.Id:D} · SHA-256 {evidence.Sha256}",actor:"system"));
    }

    private static RentalSimulationOrder PrepareCancellationAgreement(RentalSimulationOrder order,RentalCancellation cancellation,string actor)
    {
        var terms=cancellation.ReturnSettlement
            ? $"原协议 {order.Agreement.Version}。归还清单 {order.ReturnChecklist!.Id:D}。租金保留，押金 ¥{order.Agreement.DepositCents/100m:0.00} 冻结。"
                +$"双方同意扣除逾期费 ¥30.00 和维修费 ¥120.00，余额 ¥{(order.Agreement.DepositCents-15000)/100m:0.00} 由本辖区团长独立复核通过后原路退回。"
            : $"签署原版 {order.Agreement.Version}。设备故障，尚未交付，双方同意取消本单。"
                +$"原路退还租金 ¥{order.Agreement.RentCents/100m:0.00}、押金 ¥{order.Agreement.DepositCents/100m:0.00}，不扣任何费用。";
        terms+=$"随单附上已见证片段 {cancellation.WitnessId:D}。";
        var version=Guid.NewGuid();
        var updated=cancellation with {AgreementId=version,AgreementText=terms,AgreementConfirmedBy=[],
            AgreementSha256=AgreementDigest(order,version,terms,cancellation.WitnessSha256)};
        return Move(order with {Cancellation=updated},order.Stage,
            Receipt(order,"取消与退款补充协议待确认",$"版本 {updated.AgreementId:D}。{terms}",actor:actor));
    }

    private static string AgreementDigest(RentalSimulationOrder order,Guid version,string text,string witnessHash)=>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{order.Key:D}\n{version:D}\n{witnessHash}\n{text}")));

    private static RentalSimulationOrder ConfirmCancellationAgreement(RentalSimulationOrder order,RentalCancellation cancellation,
        string[] confirmed,string actor)
    {
        if(cancellation.ReturnSettlement&&AgreementDigest(order,cancellation.AgreementId!.Value,
            cancellation.AgreementText!,cancellation.WitnessSha256)!=cancellation.AgreementSha256)
            throw Rejected("补充协议内容已变化，请重新核对。");
        var updated=cancellation with {AgreementConfirmedBy=[..confirmed,actor]};
        order=Move(order with {Cancellation=updated},order.Stage,
            Receipt(order,"补充协议个人确认",$"确认版本 {updated.AgreementId:D} 及见证附件 {updated.WitnessId:D}。",actor:actor));
        if(updated.AgreementConfirmedBy.Length!=2)return order;
        if(updated.ReturnSettlement)return Move(order,order.Stage,
            Receipt(order,"补充协议双方已确认",$"版本 {updated.AgreementId:D} 等待独立复核。押金维持冻结。",actor:"system"));

        var rent=order.Receipts.Single(r=>r.Type=="租金付款");
        var deposit=order.Receipts.Single(r=>r.Type=="押金付款");
        var amount=checked(order.Agreement.RentCents+order.Agreement.DepositCents);
        if(rent.AmountCents!=order.Agreement.RentCents||deposit.AmountCents!=order.Agreement.DepositCents
            ||order.SandboxPayment?.PaymentId is not {} original||order.SandboxRefund is not null)
            throw Rejected("原付款凭据不完整，或本单已有退款申请。");
        var refund=new RentalSandboxRefund(Guid.NewGuid(),original,updated.AgreementId!.Value,amount,null,null);
        return Move(order with {SandboxRefund=refund},RentalSimulationStage.RefundPending,
            Receipt(order,"取消与退款补充协议生效",$"双方确认版本 {updated.AgreementId:D}，订单取消且停止交付。",actor:"system"),
            Receipt(order,"原路退款申请",$"根据补充协议 {updated.AgreementId:D} 退回租金和押金。原收款分项 {rent.Number}、{deposit.Number}。",
                amount,deposit.Number,actor:"system"));
    }

    private static RentalSimulationOrder ResolveWitnessedReturn(RentalSimulationOrder order,string actor,Guid? version,string reason)
    {
        RequireReason(reason);
        if(order.Participants is not {CaptainDistrictId:not null} parties
            ||order.Cancellation is not {ReturnSettlement:true,Declined:false,AgreementId:{} id,AgreementText:{} terms,
                AgreementConfirmedBy:{} signers} cancellation||version!=id
            ||signers.Length!=2||!signers.Contains(parties.Customer)||!signers.Contains(parties.Merchant)
            ||!cancellation.WitnessConfirmedBy.Contains(parties.Customer)||!cancellation.WitnessConfirmedBy.Contains(parties.Merchant))
            throw Rejected("请先核对双方确认的私聊见证和同一份补充协议。");
        var verified=cancellation.PlatformProof is {} proof
            ?OrderWitnessScopeFor(order)==proof.Order&&proof.ExcerptId==cancellation.WitnessId&&proof.ContractId==id
                &&proof.MatchesSubjects(parties.Customer,parties.Merchant)&&proof.ExcerptDigest==cancellation.WitnessSha256
                &&proof.ContractDigest==cancellation.AgreementSha256
                &&proof.ContractDigest==WitnessDocument.Digest([OrderWitnessDocument.Create(proof.Order,proof.ExcerptId,proof.ExcerptDigest,terms)])
                &&terms==WitnessedReturnTerms(order)
            :!parties.PlatformWitnessRequired&&cancellation.Evidence is {} witness&&witness.Sha256==cancellation.WitnessSha256
                &&cancellation.CreateEvidence(order).Sha256==witness.Sha256
                &&AgreementDigest(order,id,terms,witness.Sha256)==cancellation.AgreementSha256;
        if(!verified)throw Rejected("见证与补充协议无法核对。");
        var checklist=order.ReturnChecklist!;
        if(!checklist.HasBothEvidence(parties)||!checklist.Evidence.Any(e=>e.Repair)
            ||RentalSimulationTerms.CalculateLateFee(checklist.BusinessTime)!=3000)
            throw Rejected("归还及维修凭据不齐全，或逾期金额与协议不符。");
        var reviewed=Receipt(order,"团长独立复核通过",
            $"{reason} · 归还清单 {checklist.Id:D} · 见证 {cancellation.WitnessId:D} · 补充协议 {id:D}。",15000,
            actor:actor,checklist:checklist.Id);
        return RequestRefund(Move(order,order.Stage,reviewed),3000,RentalSimulationTerms.DemonstratedRepairCents,"system");
    }
}
