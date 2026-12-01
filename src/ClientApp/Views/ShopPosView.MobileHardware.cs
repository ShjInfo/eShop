using System.Text.Json;
using eShop.ClientApp.Services.Pos;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private const string MobileBluetooth="蓝牙",MobileWifi="Wi-Fi";
    private readonly Entry _mobilePrinterAddress=Input("PosPrinterAddress");
    private readonly Entry _mobilePrinterPort=new(){Text="9100",Keyboard=Keyboard.Numeric,AutomationId="PosPrinterPort"};
    private readonly Picker _mobileBluetooth=new(){Title="已配对的东为打印机",AutomationId="PosBluetoothPrinter",FontSize=14};
    private View _mobileWifiFields,_mobileBluetoothFields;
    private bool _mobileHardwareAttached;

    private View BuildMobileHardwareWorkspace()
    {
        foreach(var view in new View[]{_hardware,_paper,_printer,_receiptEncoding,_printerState,_mobilePrinterAddress,_mobilePrinterPort,_mobileBluetooth})DetachPosView(view);
        if(!_mobileHardwareAttached)
        {
            _mobileHardwareAttached=true;
            _hardware.SelectedIndexChanged+=(_,_)=>ShowMobilePrinterFields();
            _mobileBluetooth.ItemDisplayBinding=new Binding(nameof(PosBluetoothDevice.DisplayName));
        }
        _hardware.ItemsSource=OperatingSystem.IsAndroid()?new[]{"未连接",MobileBluetooth,MobileWifi}:new[]{"未连接",MobileWifi};
        _mobilePrinterAddress.Placeholder="打印机 IP，例如 192.168.1.80";
        _mobileBluetoothFields=new VerticalStackLayout {Spacing=8,Children={
            BusinessPageTypography.Body("先在手机系统中配对东为打印机，再读取已配对设备。此入口支持蓝牙串口小票机。"),
            Action("读取已配对打印机","PosListBluetoothPrinters",ReadMobileBluetoothPrintersAsync),Field("选择打印机",_mobileBluetooth)}};
        _mobileWifiFields=new VerticalStackLayout {Spacing=8,Children={
            BusinessPageTypography.Body("手机与打印机连接同一局域网。填写打印机网络自检页上的 IP 和打印端口。"),
            Field("打印机 IP",_mobilePrinterAddress),Field("打印端口",_mobilePrinterPort)}};
        var body=new VerticalStackLayout {Spacing=10,Children={
            BusinessPageTypography.Body("东为热敏小票机 · 使用支持 ESC/POS 的蓝牙串口或网络型号。保存设置与实际出纸分别确认。"),
            Field("连接方式",_hardware),_mobileBluetoothFields,_mobileWifiFields,
            Field("打印机名称（备注）",_printer),Field("纸宽",_paper),Field("中文编码",_receiptEncoding),_printerState,
            Action("检测连接","PosProbePrinter",ProbeMobilePrinterAsync),Action("保存本机设置","PosSaveHardware",SaveHardwareSettingsAsync),
            Action("预览小票版式","PosPreviewReceipt",PreviewReceiptAsync),Action("打印测试小票（非交易）","PosTestPrinter",PrintHardwareTestAsync),
            Action("打印已入账小票","PosPrint",PrintAsync),Action("保存小票 PDF","PosSavePdf",SavePdfAsync)}};
        LoadMobileHardwareSettings();return body;
    }

    private void ShowMobilePrinterFields()
    {
        if(_mobileWifiFields is not null)_mobileWifiFields.IsVisible=_hardware.SelectedItem as string==MobileWifi;
        if(_mobileBluetoothFields is not null)_mobileBluetoothFields.IsVisible=_hardware.SelectedItem as string==MobileBluetooth;
    }

    private PosHardwareOptions ReadMobileHardwareOptions()
    {
        var mode=_hardware.SelectedItem as string;
        var device=_mobileBluetooth.SelectedItem as PosBluetoothDevice;
        var port=9100;
        if(mode==MobileWifi&&!int.TryParse(_mobilePrinterPort.Text?.Trim(),out port))throw new FormatException("打印端口应为 1 至 65535。");
        var options=new PosHardwareOptions(mode==MobileBluetooth?"Bluetooth":mode==MobileWifi?"Network":"Fake",
            string.IsNullOrWhiteSpace(_printer.Text)?device?.Name??"东为小票机":_printer.Text.Trim(),_paper.SelectedIndex==1?58:80,"Fake",
            _receiptEncoding.SelectedItem?.ToString()??"GBK",_mobilePrinterAddress.Text?.Trim(),port,device?.Address);
        try{options.Validate();}
        catch(ArgumentException error){throw new FormatException(error.Message,error);}
        return options;
    }

    private void LoadMobileHardwareSettings()
    {
        if(_mobileWifiFields is null)return;
        _hardware.SelectedIndex=0;_paper.SelectedIndex=0;_receiptEncoding.SelectedItem="GBK";_printer.Text="东为小票机";
        _mobilePrinterAddress.Text="";_mobilePrinterPort.Text="9100";_mobileBluetooth.ItemsSource=Array.Empty<PosBluetoothDevice>();
        _printerState.Text="尚未连接打印机。";
        try
        {
            var saved=Preferences.Default.Get(HardwarePreference,"");
            if(!string.IsNullOrWhiteSpace(saved))
            {
                var options=JsonSerializer.Deserialize<PosHardwareOptions>(saved);options?.Validate();
                if(options is not null)
                {
                    _hardware.SelectedItem=options.Receipt==ReceiptAdapter.Network?MobileWifi:options.Receipt==ReceiptAdapter.Bluetooth?MobileBluetooth:"未连接";
                    _paper.SelectedIndex=options.PaperWidth==58?1:0;_receiptEncoding.SelectedItem=options.EncodingName;_printer.Text=options.PrinterName;
                    _mobilePrinterAddress.Text=options.NetworkAddress;_mobilePrinterPort.Text=options.NetworkPort.ToString();
                    if(options.BluetoothAddress is {} address){var device=new PosBluetoothDevice(options.PrinterName,address);_mobileBluetooth.ItemsSource=new[]{device};_mobileBluetooth.SelectedItem=device;}
                    _printerState.Text="已读取本人、本店、当前终端的本机设置，尚未检测连接。";
                }
            }
        }
        catch(Exception error) when(error is JsonException or ArgumentException or NullReferenceException)
        {_printerState.Text="保存的打印设置无效，请重新选择并保存。";}
        ShowMobilePrinterFields();
    }

    private async Task ReadMobileBluetoothPrintersAsync(CancellationToken ct)
    {
        try
        {
#if ANDROID
            var devices=await AndroidPosBluetoothPrinter.PairedAsync();ct.ThrowIfCancellationRequested();
            var previous=(_mobileBluetooth.SelectedItem as PosBluetoothDevice)?.Address;
            _mobileBluetooth.ItemsSource=devices;_mobileBluetooth.SelectedItem=devices.FirstOrDefault(x=>x.Address==previous);
            _printerState.Text=devices.Length==0?"没有已配对的串口打印机，请先在系统中配对东为打印机。":"请选择东为打印机，再检测连接和测试出纸。";
#else
            await Task.CompletedTask;_printerState.Text="当前平台请使用 Wi-Fi 打印。";
#endif
        }
        catch(Exception error) when(error is PermissionException or InvalidOperationException or NotSupportedException)
        {_printerState.Text=error.Message;}
    }

    private async Task ProbeMobilePrinterAsync(CancellationToken ct)
    {
        try
        {
            var options=ReadMobileHardwareOptions();var renderer=new EscPosReceiptRenderer(options);
            if(options.Receipt==ReceiptAdapter.Network)await new TcpPosPrinter(options,renderer).ProbeAsync(ct);
#if ANDROID
            else if(options.Receipt==ReceiptAdapter.Bluetooth)await new AndroidPosBluetoothPrinter(options,renderer).ProbeAsync(ct);
#endif
            else{_printerState.Text="尚未连接打印机，请先选择连接方式。";return;}
            _printerState.Text="连接可达，尚未发送打印内容；请用非交易测试小票核对实际出纸。";
        }
        catch(Exception error) when(error is IOException or TimeoutException or ArgumentException or InvalidOperationException or NotSupportedException or PermissionException)
        {_printerState.Text=$"连接未确认 · {error.Message}";}
    }

    private static IReceiptPrinter CreateMobileBluetoothPrinter(PosHardwareOptions options,IReceiptRenderer renderer)
    {
#if ANDROID
        return new AndroidPosBluetoothPrinter(options,renderer);
#else
        throw new NotSupportedException("当前平台请使用 Wi-Fi 打印。");
#endif
    }
}
