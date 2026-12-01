namespace eShop.ClientApp.Services.Pos;

public static class PosHardwareTestReceipt
{
    public static PosReceipt Create(string store,string terminal,DateTimeOffset now)=>new(
        store,"DEVICE TEST · 非交易小票",terminal,"设备检测",now,
        [new("中文测试：街商汇 热敏小票",1,0,0),new("ABC abc 0123456789",1,0,0)],
        0,0,0,0,[],0,Kind:PosReceiptKind.DeviceTest);

    public static PosReceipt DesignSample(string store,string terminal,DateTimeOffset now)=>new(
        store,"LAYOUT-PREVIEW",terminal,"示例收银员",now,
        [new("示例商品：保温杯（雾白 / 500ml）",1,19.90m,19.90m),new("示例商品：矿泉水",2,3.50m,7.00m)],
        26.90m,2m,0,24.90m,[new(PosPaymentMethod.Cash,24.90m,5.10m)],5.10m,
        ElectronicReceiptUrl:"https://example.invalid/receipt-preview",Received:30m,Kind:PosReceiptKind.LayoutSample);
}
