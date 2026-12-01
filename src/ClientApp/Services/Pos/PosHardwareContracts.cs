#nullable enable
using System.Text;

namespace eShop.ClientApp.Services.Pos;

public enum ReceiptAdapter
{
    EscPos,
    WindowsSpooler,
    Fake,
    Network,
    Bluetooth
}

public enum DrawerAdapter
{
    PrinterPulse,
    Fake
}

public enum CashDrawerReason
{
    CashSale,
    CashRefund,
    ShiftOpen,
    ShiftClose,
    Test
}

public enum PosPaymentMethod
{
    Cash,
    BankCard,
    AggregateQr
}

public enum PosPaymentStatus
{
    Pending,
    Paid,
    Failed,
    Refunded,
    PartiallyRefunded
}

public sealed record PosPaymentIntent(
    Guid PaymentKey,
    PosPaymentMethod Method,
    decimal Amount,
    PosPaymentStatus Status,
    string? ProviderReference,
    DateTimeOffset CreatedOnUtc);

public static class PosPaymentTransitions
{
    public static bool CanTransition(PosPaymentStatus from, PosPaymentStatus to) => (from, to) switch
    {
        (PosPaymentStatus.Pending, PosPaymentStatus.Paid) => true,
        (PosPaymentStatus.Pending, PosPaymentStatus.Failed) => true,
        (PosPaymentStatus.Paid, PosPaymentStatus.Refunded) => true,
        (PosPaymentStatus.Paid, PosPaymentStatus.PartiallyRefunded) => true,
        (PosPaymentStatus.PartiallyRefunded, PosPaymentStatus.Refunded) => true,
        (PosPaymentStatus.PartiallyRefunded, PosPaymentStatus.PartiallyRefunded) => true,
        _ => false
    };

    public static PosPaymentStatus Apply(PosPaymentStatus current, PosPaymentStatus next)
    {
        if (!CanTransition(current, next))
            throw new InvalidOperationException($"支付状态不能从 {current} 变为 {next}。");
        return next;
    }
}

public sealed record PosReceiptLine(
    string Name,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    decimal Discount = 0);

public sealed record PosReceiptPayment(
    PosPaymentMethod Method,
    decimal Amount,
    decimal Change = 0,
    string? Reference = null);

public enum PosReceiptKind { Sale, DeviceTest, LayoutSample, SimulatedSale }

public sealed record PosReceipt(
    string StoreName,
    string OrderNumber,
    string TerminalName,
    string CashierName,
    DateTimeOffset CreatedOnUtc,
    IReadOnlyList<PosReceiptLine> Lines,
    decimal Subtotal,
    decimal Discount,
    decimal Tax,
    decimal Total,
    IReadOnlyList<PosReceiptPayment> Payments,
    decimal Change,
    string? MemberCode = null,
    long PointsEarned = 0,
    long PointsBalance = 0,
    string? CouponCode = null,
    long PointsRedeemed = 0,
    string? ClaimCode = null,
    string? ElectronicReceiptUrl = null,
    string? ShopAddress = null,
    long ShiftId = 0,
    decimal? Received = null,
    decimal RefundedAmount = 0,
    PosReceiptKind Kind = PosReceiptKind.Sale);

public interface IReceiptRenderer
{
    byte[] Render(PosReceipt receipt);
}

public interface IReceiptPrinter
{
    Task PrintAsync(PosReceipt receipt, CancellationToken ct = default);
    Task OpenDrawerAsync(CashDrawerReason reason, CancellationToken ct = default);
}

public interface ICashDrawer
{
    Task OpenAsync(CashDrawerReason reason, CancellationToken ct = default);
}

public interface IRawDocumentPrinter
{
    Task PrintRawAsync(byte[] bytes, CancellationToken ct = default);
}

public sealed record PosHardwareOptions(
    string ReceiptAdapter,
    string PrinterName,
    int PaperWidth,
    string DrawerAdapter,
    string EncodingName = "UTF-8",
    string? NetworkAddress = null,
    int NetworkPort = 9100,
    string? BluetoothAddress = null)
{
    public static PosHardwareOptions Default { get; } = new("EscPos", "", 80, "PrinterPulse");

    public int Columns => PaperWidth == 58 ? 32 : 48;

    public void Validate()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (!Enum.TryParse<ReceiptAdapter>(ReceiptAdapter, ignoreCase: true, out var receipt) || !Enum.IsDefined(receipt))
            throw new ArgumentException("小票适配器无效。", nameof(ReceiptAdapter));
        if (!Enum.TryParse<DrawerAdapter>(DrawerAdapter, ignoreCase: true, out var drawer) || !Enum.IsDefined(drawer))
            throw new ArgumentException("钱箱适配器无效。", nameof(DrawerAdapter));
        if (PaperWidth is not (58 or 80))
            throw new ArgumentException("小票纸宽只支持 58mm 或 80mm。", nameof(PaperWidth));
        if (PrinterName.Length > 200)
            throw new ArgumentException("打印机名称过长。", nameof(PrinterName));
        if(receipt==global::eShop.ClientApp.Services.Pos.ReceiptAdapter.Network)
        {
            if(!System.Net.IPAddress.TryParse(NetworkAddress,out var address)||address.Equals(System.Net.IPAddress.Any)||address.Equals(System.Net.IPAddress.IPv6Any))
                throw new ArgumentException("请填写打印机的有效 IP 地址。",nameof(NetworkAddress));
            if(NetworkPort is <1 or >65535)throw new ArgumentException("打印端口应为 1 至 65535。",nameof(NetworkPort));
        }
        if(receipt==global::eShop.ClientApp.Services.Pos.ReceiptAdapter.Bluetooth&&
            (BluetoothAddress?.Split(':') is not {Length:6} parts||parts.Any(part=>part.Length!=2||!byte.TryParse(part,System.Globalization.NumberStyles.HexNumber,System.Globalization.CultureInfo.InvariantCulture,out _))))
            throw new ArgumentException("请先选择已配对的蓝牙打印机。",nameof(BluetoothAddress));
        try
        {
            Encoding.GetEncoding(EncodingName);
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException("小票编码无效。", nameof(EncodingName), error);
        }
    }

    public ReceiptAdapter Receipt => Enum.Parse<ReceiptAdapter>(ReceiptAdapter, ignoreCase: true);
    public DrawerAdapter Drawer => Enum.Parse<DrawerAdapter>(DrawerAdapter, ignoreCase: true);
}

public static class PosBarcode
{
    public const int MaximumLength = 128;

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new FormatException("请扫描或输入条码。");
        var value = raw.Trim('\r', '\n', '\t', ' ').Normalize(NormalizationForm.FormKC);
        if (value.Length is 0 or > MaximumLength || value.Any(char.IsControl))
            throw new FormatException("条码格式无效。");
        return value;
    }
}
