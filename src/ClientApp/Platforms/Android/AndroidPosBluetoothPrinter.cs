#if ANDROID
using Android.Bluetooth;
using eShop.ClientApp.Services.Pos;

namespace eShop.ClientApp.Services.Pos;

internal sealed class BluetoothPrinterPermission:Permissions.BasePlatformPermission
{
    public BluetoothPrinterPermission(){}
    public override (string androidPermission,bool isRuntime)[] RequiredPermissions=>
        OperatingSystem.IsAndroidVersionAtLeast(31)?[(global::Android.Manifest.Permission.BluetoothConnect,true)]:[];
}

internal sealed class AndroidPosBluetoothPrinter(PosHardwareOptions options,IReceiptRenderer renderer):IReceiptPrinter,IRawDocumentPrinter
{
    private static BluetoothAdapter Adapter=>
        (global::Android.App.Application.Context.GetSystemService(global::Android.Content.Context.BluetoothService) as BluetoothManager)?.Adapter
        ??throw new NotSupportedException("这台手机没有可用的蓝牙功能。");

    internal static async Task<PosBluetoothDevice[]> PairedAsync()
    {
        if(await Permissions.RequestAsync<BluetoothPrinterPermission>()!=PermissionStatus.Granted)
            throw new PermissionException("未获得蓝牙连接权限，请在设备页授权后重试。");
        if(!Adapter.IsEnabled)throw new InvalidOperationException("请先打开手机蓝牙，并在系统中配对东为打印机。");
        return Adapter.BondedDevices?.Where(x=>x.Type!=BluetoothDeviceType.Le)
            .Select(x=>new PosBluetoothDevice(x.Name??"蓝牙打印机",x.Address!)).OrderBy(x=>x.Name).ToArray()??[];
    }

    public async Task PrintAsync(PosReceipt receipt,CancellationToken ct=default)=>await SendAsync(renderer.Render(receipt),ct);
    internal Task ProbeAsync(CancellationToken ct)=>SendAsync(null,ct);
    public Task PrintRawAsync(byte[] bytes,CancellationToken ct=default)=>SendAsync(bytes,ct);

    private async Task SendAsync(byte[] bytes,CancellationToken ct)
    {
        options.Validate();
        if(await Permissions.CheckStatusAsync<BluetoothPrinterPermission>()!=PermissionStatus.Granted)
            throw new PermissionException("请先在设备页读取已配对打印机并授权蓝牙连接。");
        if(!Adapter.IsEnabled)throw new InvalidOperationException("手机蓝牙未开启。");
        using var device=Adapter.GetRemoteDevice(options.BluetoothAddress);
        if(device is null||device.BondState!=Bond.Bonded||device.Type==BluetoothDeviceType.Le)
            throw new InvalidOperationException("请选择已配对、支持串口小票打印的东为设备；低功耗蓝牙机型需按型号适配。");
        using var socket=device.CreateRfcommSocketToServiceRecord(Java.Util.UUID.FromString("00001101-0000-1000-8000-00805F9B34FB"))
            ??throw new IOException("无法建立打印机连接。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var cancel=timeout.Token.Register(()=>{try{socket.Close();}catch(Exception){}});
        try
        {
            await Task.Run(()=>
            {
                socket.Connect();timeout.Token.ThrowIfCancellationRequested();
                if(bytes is not null){socket.OutputStream!.Write(bytes,0,bytes.Length);socket.OutputStream.Flush();}
                timeout.Token.ThrowIfCancellationRequested();
            },CancellationToken.None);
        }
        catch(Exception error) when(timeout.IsCancellationRequested)
        {ct.ThrowIfCancellationRequested();throw new TimeoutException("蓝牙连接或发送超时，请检查打印机；不会自动重打。",error);}
        catch(Java.Lang.Exception error){throw new IOException("蓝牙连接或发送失败，请核对打印机型号与连接状态；不会自动重打。",error);}
    }

    public Task OpenDrawerAsync(CashDrawerReason reason,CancellationToken ct=default)=>throw new NotSupportedException("手机无线打印不操作钱箱。");
}
#endif
