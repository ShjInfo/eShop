using System.Security.Cryptography;
using System.Text;

namespace eShop.WebApp.Services.Commerce;

internal sealed record RentalCancellation(Guid WitnessId,string[] WitnessConfirmedBy,string WitnessSha256="",RentalEvidence? Evidence=null,
    Guid? AgreementId=null,string? AgreementText=null,string[]? AgreementConfirmedBy=null,bool Declined=false)
{
    public static string[] Chat(RentalSimulationOrder order)=>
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
    private static bool CanNegotiate(RentalSimulationOrder order)=>
        order is {Stage:RentalSimulationStage.Paid,SandboxPayment:{AlipayTest:true,PaidAt:not null},HandoverChecklist:null}
        &&order.Cancellation?.Declined!=true;

    private static RentalSimulationOrder ApplyCancellation(RentalSimulationOrder order,string actor,
        RentalParticipantAction action,Guid? target,RentalEvidence? evidence)
    {
        var cancellation=order.Cancellation;
        if(action==RentalParticipantAction.OpenCancellationWitness&&cancellation is null)
        {
            var opened=new RentalCancellation(Guid.NewGuid(),[]);
            opened=opened with {WitnessSha256=opened.CreateEvidence(order).Sha256};
            return Move(order with {Cancellation=opened},order.Stage,
                Receipt(order,"待确认私聊见证",$"开启交付前取消协商模拟。待核对片段 {opened.WitnessId:D}。",actor:actor));
        }
        if(cancellation is null)throw Rejected("请先开启模拟协商。");

        return action switch
        {
            RentalParticipantAction.ConfirmCancellationWitness when target==cancellation.WitnessId
                &&!cancellation.WitnessConfirmedBy.Contains(actor)&&cancellation.Evidence is null
                =>ConfirmCancellationWitness(order,cancellation,actor,evidence),
            RentalParticipantAction.PrepareCancellationAgreement when target==cancellation.WitnessId
                &&cancellation.Evidence is not null&&cancellation.AgreementId is null
                =>PrepareCancellationAgreement(order,cancellation,actor),
            RentalParticipantAction.ConfirmCancellationAgreement when target is not null&&target==cancellation.AgreementId
                &&cancellation.AgreementConfirmedBy is {} confirmed&&!confirmed.Contains(actor)
                =>ConfirmCancellationAgreement(order,cancellation,confirmed,actor),
            RentalParticipantAction.DeclineCancellation when target==(cancellation.AgreementId??cancellation.WitnessId)
                =>Move(order with {Cancellation=cancellation with {Declined=true}},order.Stage,
                    Receipt(order,"协商取消未达成","继续按原协议办理。未发起退款。",actor:actor)),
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
        var terms=$"签署原版 {order.Agreement.Version}。设备故障，尚未交付，双方同意取消本单。"
            +$"原路退还租金 ¥{order.Agreement.RentCents/100m:0.00}、押金 ¥{order.Agreement.DepositCents/100m:0.00}，不扣任何费用。"
            +$"随单附上已见证片段 {cancellation.WitnessId:D}。";
        var updated=cancellation with {AgreementId=Guid.NewGuid(),AgreementText=terms,AgreementConfirmedBy=[]};
        return Move(order with {Cancellation=updated},order.Stage,
            Receipt(order,"取消与退款补充协议待确认",$"版本 {updated.AgreementId:D}。{terms}",actor:actor));
    }

    private static RentalSimulationOrder ConfirmCancellationAgreement(RentalSimulationOrder order,RentalCancellation cancellation,
        string[] confirmed,string actor)
    {
        var updated=cancellation with {AgreementConfirmedBy=[..confirmed,actor]};
        order=Move(order with {Cancellation=updated},order.Stage,
            Receipt(order,"补充协议个人确认",$"确认版本 {updated.AgreementId:D} 及见证附件 {updated.WitnessId:D}。",actor:actor));
        if(updated.AgreementConfirmedBy.Length!=2)return order;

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
}
