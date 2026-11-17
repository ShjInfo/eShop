#nullable enable
using System.Globalization;
using System.Text;

namespace eShop.ClientApp.Services.Pos;

public sealed class EscPosReceiptRenderer : IReceiptRenderer
{
    private static readonly byte[] Initialise = [0x1B, 0x40];
    private static readonly byte[] Cut = [0x1D, 0x56, 0x00];
    private static readonly byte[] DrawerPulse = [0x1B, 0x70, 0x00, 0x19, 0xFA];
    private readonly PosHardwareOptions _options;
    private readonly Encoding _encoding;

    public EscPosReceiptRenderer(PosHardwareOptions options)
    {
        options.Validate();
        _options = options;
        _encoding = Encoding.GetEncoding(options.EncodingName);
    }

    public byte[] Render(PosReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        using var output = new MemoryStream();
        Write(output, Initialise);
        WriteLine(output, receipt.StoreName, center: true, bold: true);
        if(!string.IsNullOrWhiteSpace(receipt.ShopAddress))WriteWrapped(output,receipt.ShopAddress);
        WriteLine(output, receipt.OrderNumber, center: true);
        if(receipt.ShiftId>0)WriteLine(output,$"班次 #{receipt.ShiftId}",center:true);
        WriteLine(output, $"{receipt.TerminalName} / {receipt.CashierName}", center: true);
        WriteLine(output, receipt.CreatedOnUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)+" UTC", center: true);
        WriteLine(output, new string('-', _options.Columns));
        foreach (var line in receipt.Lines)
        {
            WriteWrapped(output, line.Name);
            var quantity = $"{line.Quantity:0.###} x {line.UnitPrice:0.00}";
            WritePair(output, quantity, line.Amount.ToString("0.00", CultureInfo.InvariantCulture));
            if (line.Discount > 0)
                WritePair(output, "折扣", "-" + line.Discount.ToString("0.00", CultureInfo.InvariantCulture));
        }
        WriteLine(output, new string('-', _options.Columns));
        WritePair(output, "小计", receipt.Subtotal.ToString("0.00", CultureInfo.InvariantCulture));
        if (receipt.Discount > 0)
            WritePair(output, "优惠", "-" + receipt.Discount.ToString("0.00", CultureInfo.InvariantCulture));
        WritePair(output, "税额", receipt.Tax.ToString("0.00", CultureInfo.InvariantCulture));
        WritePair(output, "合计", receipt.Total.ToString("0.00", CultureInfo.InvariantCulture), bold: true);
        foreach (var payment in receipt.Payments)
        {
            var label = payment.Method switch
            {
                PosPaymentMethod.Cash => "现金",
                PosPaymentMethod.BankCard => "银行卡",
                _ => payment.Reference is null ? "聚合扫码" : "手工扫码"
            };
            WritePair(output, label, payment.Amount.ToString("0.00", CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(payment.Reference))
                WriteLine(output, "参考号 " + payment.Reference);
        }
        if(receipt.Received is { } received)WritePair(output,"实收",received.ToString("0.00",CultureInfo.InvariantCulture));
        WritePair(output, "找零", receipt.Change.ToString("0.00", CultureInfo.InvariantCulture));
        if(receipt.RefundedAmount>0)WritePair(output,"累计退款",receipt.RefundedAmount.ToString("0.00",CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(receipt.MemberCode))
            WriteLine(output, "会员 " + receipt.MemberCode);
        if (receipt.PointsEarned != 0 || receipt.PointsBalance != 0)
            WritePair(output, "本单积分 / 余额", $"{receipt.PointsEarned} / {receipt.PointsBalance}");
        if (receipt.PointsRedeemed > 0)
            WritePair(output, "抵扣积分", receipt.PointsRedeemed.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(receipt.CouponCode))
            WriteLine(output, "优惠券 " + receipt.CouponCode);
        WriteLine(output, new string('-', _options.Columns));
        if (!string.IsNullOrEmpty(receipt.ClaimCode))
        {
            WriteLine(output, "打开我的订单扫码认领", center: true);
            WriteClaimQr(output, receipt.ClaimCode);
            WriteWrapped(output, receipt.ClaimCode);
        }
        if(!string.IsNullOrWhiteSpace(receipt.ElectronicReceiptUrl))
        {
            WriteLine(output,"电子小票 · 扫码查看",center:true);
            WriteClaimQr(output,receipt.ElectronicReceiptUrl);
        }
        WriteLine(output, "谢谢惠顾", center: true);
        Write(output, Cut);
        return output.ToArray();
    }

    private static void WriteClaimQr(Stream output, string code)
    {
        var payload = Encoding.ASCII.GetBytes(code);
        var size = payload.Length + 3;
        Write(output, [0x1B, 0x61, 1]); // Center the QR symbol.
        Write(output, [0x1D, 0x28, 0x6B, 4, 0, 49, 65, 50, 0]); // QR model 2.
        Write(output, [0x1D, 0x28, 0x6B, 3, 0, 49, 67, 5]); // Module size.
        Write(output, [0x1D, 0x28, 0x6B, 3, 0, 49, 69, 49]); // ECC M.
        Write(output, [0x1D, 0x28, 0x6B, (byte)size, (byte)(size >> 8), 49, 80, 48]);
        Write(output, payload);
        Write(output, [0x1D, 0x28, 0x6B, 3, 0, 49, 81, 48, 0x0A, 0x1B, 0x61, 0]);
    }

    public static byte[] OpenCashDrawer() => DrawerPulse;

    private void WritePair(Stream output, string left, string right, bool bold = false)
    {
        var width = _options.Columns;
        var leftWidth = DisplayWidth(left);
        var rightWidth = DisplayWidth(right);
        if (leftWidth + rightWidth + 1 > width)
        {
            WriteWrapped(output, left);
            WriteLine(output, new string(' ', Math.Max(0, width - rightWidth)) + right, bold: bold);
            return;
        }
        WriteLine(output, left + new string(' ', width - leftWidth - rightWidth) + right, bold: bold);
    }

    private void WriteWrapped(Stream output, string text)
    {
        foreach (var line in Wrap(text ?? "", _options.Columns))
            WriteLine(output, line);
    }

    private void WriteLine(Stream output, string text, bool center = false, bool bold = false)
    {
        var line = text ?? "";
        if (center)
        {
            var width = DisplayWidth(line);
            if (width < _options.Columns)
                line = new string(' ', (_options.Columns - width) / 2) + line;
        }
        if (bold)
            Write(output, [0x1B, 0x45, 0x01]);
        Write(output, _encoding.GetBytes(line));
        Write(output, [0x0A]);
        if (bold)
            Write(output, [0x1B, 0x45, 0x00]);
    }

    private static void Write(Stream output, ReadOnlySpan<byte> bytes) => output.Write(bytes);

    internal static string[] Wrap(string text, int columns)
    {
        var lines = new List<string>();
        var line = new StringBuilder();
        var width = 0;
        var elements = StringInfo.GetTextElementEnumerator(text.Replace("\r\n", "\n").Replace('\r', '\n'));
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            if (element == "\n")
            {
                lines.Add(line.ToString());
                line.Clear();
                width = 0;
                continue;
            }
            var elementWidth = DisplayWidth(element);
            if (width > 0 && width + elementWidth > columns)
            {
                lines.Add(line.ToString());
                line.Clear();
                width = 0;
            }
            line.Append(element);
            width += elementWidth;
        }
        if (line.Length > 0 || lines.Count == 0)
            lines.Add(line.ToString());
        return lines.ToArray();
    }

    internal static int DisplayWidth(string text)
    {
        var width = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            width += element.Any(character => character is >= '\u1100' and <= '\uFFEF' or >= '\u2E80' and <= '\u9FFF')
                ? 2
                : 1;
        }
        return width;
    }
}
