namespace eShop.StoreCommerce;

public sealed record TradeReminder(string Kind, Guid EventKey, int ShopId, Guid RequestId, string OrderNumber,
    DateTime OccurredOnUtc, DateTime? StartsAtUtc, DateTime? EndsAtUtc)
{
    public string Title => Kind switch
    {
        "pickup-ready" => "可自提",
        "pickup-reschedule-proposed" or "pickup-reschedule-confirmed" or "pickup-reschedule-declined" => "自提改期",
        "booking-proposed" or "booking-confirmed" or "booking-declined" => "预约有变",
        _ => "退款进度"
    };

    public string Detail => Kind switch
    {
        "pickup-ready" => "店铺已备妥本单，请按订单显示的自提时间办理。",
        "pickup-reschedule-proposed" => "店铺提出新的自提时段，请打开本人订单核对。确认前仍按原安排。",
        "pickup-reschedule-confirmed" => "自提改期已确认，请按订单的新时段办理。",
        "pickup-reschedule-declined" => "本次自提改期已拒绝，原安排保留。",
        "booking-proposed" => "店铺提出改期，请查阅订单内的改期记录。",
        "booking-confirmed" => "改期已确认，请按更新后的时间办理。",
        "booking-declined" => "改期未获同意，本次提议未改变原预约。",
        "refund-requested" => "已登记退款申请，等待渠道处理。",
        "refund-processing" => "支付渠道已受理退款请求，正在处理。",
        "refund-confirmed" => "支付渠道已确认退款处理成功，到账情况请核对原付款账户。",
        _ => ""
    };
}

public sealed record TradeReminderFeed(bool Available, bool Partial, TradeReminder[] Items);
