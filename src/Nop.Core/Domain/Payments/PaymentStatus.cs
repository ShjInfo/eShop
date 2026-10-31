
using System.ComponentModel;

namespace Nop.Core.Domain.Payments
{
    /// <summary>
    /// Represents a payment status enumeration
    /// </summary>
    public enum PaymentStatus : int
    {
        [Description("未定义")]
        Undefine ,
        /// <summary>
        /// Pending
        /// </summary>
        [Description("待处理")]
        Pending = 10,
        /// <summary>
        /// Authorized
        /// </summary>
        [Description("已验证")]
        Authorized = 20,
        /// <summary>
        /// 已付款
        /// </summary>
       [Description("已支付")]
        Paid = 30,
        /// <summary>
        /// 部分退款
        /// </summary>
        [Description("申请退款")]
        AskRefundding = 32,
        /// <summary>
        /// 部分退款
        /// </summary>
        [Description("部分退款")]
        PartiallyRefunded = 35,
        /// <summary>
        /// 已退款
        /// </summary>
        [Description("已退款")]
        Refunded = 40,
        /// <summary>
        /// Voided
        /// </summary>
        [Description("无效")]
        Voided = 50,
    }
    //在使用PayPal的过程中，会出现很多交易状态，具体对应的是什么呢，下面将为大家做个介绍.
    //交易状态                   含义                                      卖家操作 
    //已完成(Completed)          付款成功，款项已存入收款人的PayPal账户；
    //                           或提现处理已完成，款项将在3-7个工作日内
    //                           存入您的银行账户                         请及时在PayPal的交易记录中查询到账款项并安排发货；
    //                                                                    或在3-7个工作日后，查看您的银行账户，以确认提现款项是否到账 
    //未结清Uncleared            付款人使用电子支票echeck付款，款项正在
    //                           处理中 款项仍未到账，                    请待付款显示为“已结清”后再发货；及时联系面颊，了解交易状况 
    //临时冻结Temporary hold     PayPal正在审查此交易.                    请在付款状态更改为“已完成”后再发货 
    //审查中Under review         PayPal长在审查此交易                     请在PayPal审查完成后再发货 
    //冻结中Held                 交易存在争议，款项已冻结                 请立即前往PayPal账户的“调解中心”，查看并解决相关事件，如有疑惑，请及时与PayPal客服联系 
    //审核中-立即发货
    //On hold-ship now           此交易处于“eBay物品付款被冻结”状态，
    //                           款项已冻结 请立即发货，                  看21天后，交易未产生任何争议，资金将自动解冻，若买家给您提出好评，资金将更快解冻 
    //待处理Pending             “付款请求“尚未获得支付；或提现申请
    //                           正在处理中                               请联系付款方或耐心等待PayPal工作人员处理您的提现申请 
    //已退款Refunded             款项人已发放退款                         请及时查收退还款项 
    //已退还Returned             由于收款人在30天内未申领付款，因此
    //                           这笔款项已被退回                         请及时查收被退还的款项 
    //已撤销Reversed             交易已撤销，款项退还付款人；             或提现失败款项已退还PayPal账户 我们将发送电子邮件给您，说明出现这种情况的原因，请及时查看退款
}
