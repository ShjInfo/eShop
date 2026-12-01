#nullable enable
using System.Globalization;
using System.Text;

namespace eShop.ClientApp.Services.Pos;

public enum PosReceiptElementKind { Text, Qr }
public enum PosReceiptAlignment { Left, Center, Right }
public sealed record PosReceiptPrintElement(string Text,PosReceiptElementKind Kind=PosReceiptElementKind.Text,
    PosReceiptAlignment Alignment=PosReceiptAlignment.Left,bool Bold=false,bool DoubleHeight=false,int QrModuleSize=4,
    string? LeftText=null,string? RightText=null,bool DoubleWidth=false);

// The printer and preview share the same wrapped lines, emphasis and QR payloads.
public sealed record PosReceiptPrintLayout(int PaperWidth,int Columns,IReadOnlyList<PosReceiptPrintElement> Elements,string EncodingName="UTF-8")
{
    public static PosReceiptPrintLayout Create(PosReceipt receipt,PosHardwareOptions options)
    {
        ArgumentNullException.ThrowIfNull(receipt);options.Validate();
        var rows=new List<PosReceiptPrintElement>();var columns=options.Columns;
        var encoding=Encoding.GetEncoding(options.EncodingName);
        int Measure(string value)=>EscPosReceiptRenderer.DisplayWidth(value,encoding);
        string Money(decimal value)=>value.ToString("0.00",CultureInfo.InvariantCulture);
        void Text(string? value,bool center=false,bool bold=false,bool tall=false,bool wide=false)
        {
            foreach(var line in EscPosReceiptRenderer.Wrap(Clean(value),wide?columns/2:columns,encoding))
                rows.Add(new(line,Alignment:center?PosReceiptAlignment.Center:PosReceiptAlignment.Left,Bold:bold,DoubleHeight:tall,DoubleWidth:wide));
        }
        void Pair(string left,string right,bool bold=false,bool tall=false)
        {
            var first=Clean(left);var last=Clean(right);
            if(Measure(first)+Measure(last)+1>columns)
            {
                Text(first,bold:bold);
                foreach(var line in EscPosReceiptRenderer.Wrap(last,columns,encoding))rows.Add(new(line,Alignment:PosReceiptAlignment.Right,Bold:bold,DoubleHeight:tall));
            }
            else rows.Add(new(first+new string(' ',columns-Measure(first)-Measure(last))+last,
                Bold:bold,DoubleHeight:tall,LeftText:first,RightText:last));
        }
        void Rule()=>Text(new string('-',columns));
        void Qr(string payload,string heading)
        {
            var bytes=Encoding.UTF8.GetByteCount(payload);
            if(bytes is <1 or >2048||payload.Any(char.IsControl))throw new ArgumentException("小票二维码内容无效或过长。");
            using var generator=new QRCoder.QRCodeGenerator();
            using var data=generator.CreateQrCode(payload,QRCoder.QRCodeGenerator.ECCLevel.M);
            var module=Math.Min(5,((options.PaperWidth==58?384:576)-16)/data.ModuleMatrix.Count);
            if(module<2)throw new ArgumentException("二维码无法适配当前纸宽。");
            Text(heading,center:true,bold:true);
            rows.Add(new(payload,PosReceiptElementKind.Qr,PosReceiptAlignment.Center,QrModuleSize:module));
        }
        Text(receipt.StoreName,center:true,bold:true,tall:true,wide:true);
        if(!string.IsNullOrWhiteSpace(receipt.ShopAddress))Text(receipt.ShopAddress,center:true);
        Text(receipt.Kind switch {PosReceiptKind.DeviceTest=>"设备测试小票 · 非交易",PosReceiptKind.LayoutSample=>"版式样张 · 非交易",PosReceiptKind.SimulatedSale=>"模拟交易 · 未扣真钱",_=>"销售小票"},center:true,bold:true);
        Rule();
        Text("单号 "+receipt.OrderNumber);
        Text("时间 "+receipt.CreatedOnUtc.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture));
        Text("终端 "+receipt.TerminalName);
        Text("收银 "+receipt.CashierName);
        if(receipt.ShiftId>0)Text($"营业记录 #{receipt.ShiftId}");
        Rule();Pair("商品 / 数量 × 单价","金额",bold:true);
        foreach(var line in receipt.Lines)
        {
            Text(line.Name,bold:true);
            Pair($"  {line.Quantity.ToString("0.####",CultureInfo.InvariantCulture)} x {Money(line.UnitPrice)}",Money(line.Amount));
            if(line.Discount>0)Pair("  其中优惠","-"+Money(line.Discount));
        }
        Text($"共 {receipt.Lines.Count} 项 / {receipt.Lines.Sum(x=>x.Quantity).ToString("0.####",CultureInfo.InvariantCulture)} 件");
        Rule();Pair("商品小计",Money(receipt.Subtotal));
        if(receipt.Discount>0)Pair("优惠合计","-"+Money(receipt.Discount));
        if(receipt.Tax!=0)Pair("税额",Money(receipt.Tax));
        Pair(receipt.Kind is PosReceiptKind.DeviceTest or PosReceiptKind.LayoutSample?"示例合计":"合计","￥"+Money(receipt.Total),bold:true,tall:true);
        Rule();
        foreach(var payment in receipt.Payments)
        {
            var label=payment.Method switch {PosPaymentMethod.Cash=>"现金",PosPaymentMethod.BankCard=>"银行卡",_=>string.IsNullOrWhiteSpace(payment.Reference)?"扫码付款":"手工扫码"};
            Pair(label,Money(payment.Amount));
            if(!string.IsNullOrWhiteSpace(payment.Reference))Text("付款参考号 "+payment.Reference);
        }
        if(receipt.Received is {} received)Pair("实收",Money(received));
        if(receipt.Payments.Any(x=>x.Method==PosPaymentMethod.Cash)||receipt.Change!=0)Pair("找零",Money(receipt.Change));
        if(receipt.RefundedAmount>0)Pair("累计退款",Money(receipt.RefundedAmount),bold:true);
        if(!string.IsNullOrWhiteSpace(receipt.MemberCode))
        {
            var code=Clean(receipt.MemberCode);Text("会员 ***"+code[^Math.Min(3,code.Length)..]);
        }
        if(receipt.PointsEarned!=0||receipt.PointsBalance!=0)Pair("本单积分 / 余额",$"{receipt.PointsEarned} / {receipt.PointsBalance}");
        if(receipt.PointsRedeemed>0)Pair("抵扣积分",receipt.PointsRedeemed.ToString(CultureInfo.InvariantCulture));
        if(!string.IsNullOrWhiteSpace(receipt.CouponCode))Text("优惠券 "+receipt.CouponCode);
        if(!string.IsNullOrWhiteSpace(receipt.ClaimCode))
        {Rule();Qr(receipt.ClaimCode,"我的订单 · 扫码认领");Text(receipt.ClaimCode,center:true);}
        if(!string.IsNullOrWhiteSpace(receipt.ElectronicReceiptUrl))
        {Rule();Qr(receipt.ElectronicReceiptUrl,receipt.Kind==PosReceiptKind.LayoutSample?"电子小票 · 示例二维码":"电子小票 · 扫码查看");}
        if(!string.IsNullOrWhiteSpace(receipt.ClaimCode)||!string.IsNullOrWhiteSpace(receipt.ElectronicReceiptUrl))Text("以上为凭据码，不是付款码",center:true);
        Rule();
        Text(receipt.Kind is PosReceiptKind.DeviceTest or PosReceiptKind.LayoutSample?"仅作测试或预览，不作交易凭据":"请保留小票，售后请联系本店",center:true);
        Text("时间为北京时间 · 金额单位：元",center:true);
        Text("街商汇 · 谢谢惠顾",center:true);
        return new(options.PaperWidth,columns,rows,options.EncodingName);
    }

    private static string Clean(string? value)
    {
        var text=new StringBuilder();
        foreach(var character in (value??"").Replace("\r\n","\n").Replace('\r','\n'))
            if(character=='\n'||(!char.IsControl(character)&&CharUnicodeInfo.GetUnicodeCategory(character)!=UnicodeCategory.Format))text.Append(character);
        return text.ToString();
    }
}
