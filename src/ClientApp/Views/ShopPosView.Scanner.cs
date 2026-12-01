using eShop.ClientApp.Services.Pos;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private bool _scannerVisible;
#if WINDOWS
    private WindowsPosScanner _directScanner;
#endif

    private bool SuppressScannerTextSubmit
    {
        get
        {
#if WINDOWS
            return _directScanner?.SuppressTextSubmit==true;
#else
            return false;
#endif
        }
    }

    private void StartDirectScanner()
    {
        if(!_scannerVisible)return;
#if WINDOWS
        if(_directScanner is not null||Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window window)return;
        try
        {
            _directScanner=new WindowsPosScanner(WinRT.Interop.WindowNative.GetWindowHandle(window),
                ()=>_scannerVisible&&_saleScope is not null&&(_barcode.IsFocused||_member.IsFocused||_pickupPreviewSession.Code is not null),
                code=>
                {
                    if(PosPickupCode.IsPickup(code)||_pickupPreviewSession.Code is not null)
                        Interlocked.Exchange(ref _lastPickupHardwareFrame,Environment.TickCount64);
                    var scope=_saleScope;var memberOnly=_memberScanOnly||_member.IsFocused;
                    Dispatcher.Dispatch(async ()=>
                    {
                        if(!_scannerVisible||scope is null||scope!=_saleScope)return;
                        _barcode.Text="";
                        if(_pickupPreviewSession.Code is not null){_barcode.Focus();return;}
                        if(_member.IsFocused)_member.Text="";
                        _scans.Enqueue(new PosScanFrame(code,memberOnly));
                        await RunAsync(ScanAsync);
                    });
                });
        }
        catch(Exception error)
        {
            System.Diagnostics.Debug.WriteLine("POS raw scanner unavailable: "+error.GetType().Name);
            _scanStatus.Text="扫码枪直接接收暂不可用，可手工输入查询。";
        }
#endif
    }

    private void ResetDirectScanner()
    {
#if WINDOWS
        _directScanner?.Reset();
#endif
    }

    private void StopDirectScanner()
    {
#if WINDOWS
        _directScanner?.Dispose();_directScanner=null;
#endif
    }
}
