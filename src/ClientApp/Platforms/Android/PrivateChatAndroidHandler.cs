using Microsoft.Maui.Handlers;

namespace eShop.ClientApp.Views;

internal sealed class PrivateChatAndroidView : HybridWebView;

internal sealed class PrivateChatAndroidHandler : HybridWebViewHandler
{
    private bool _destroyed;

    protected override void ConnectHandler(global::Android.Webkit.WebView view)
    {
        base.ConnectHandler(view);
        // The hybrid origin is local intercepted content, never a remote permission grant.
        view.SetWebChromeClient(new ChatChromeClient(this));
        view.Settings.MediaPlaybackRequiresUserGesture = true;
    }

    private sealed class ChatChromeClient(PrivateChatAndroidHandler owner) : global::Android.Webkit.WebChromeClient
    {
        private global::Android.Webkit.PermissionRequest? _pending;
        public override void OnPermissionRequest(global::Android.Webkit.PermissionRequest? request)
        {
            if (request is null) return;
            if (owner._destroyed || _pending is not null ||
                !Uri.TryCreate(request.Origin?.ToString(), UriKind.Absolute, out var origin) ||
                origin.Scheme != "https" || origin.Host != "0.0.0.1" || origin.Port != 443 ||
                request.GetResources() is not { Length: 1 } resources ||
                resources[0] != global::Android.Webkit.PermissionRequest.ResourceAudioCapture)
            { request.Deny(); return; }
            _pending = request;
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                try
                {
                    var allowed = await Permissions.RequestAsync<Permissions.Microphone>();
                    if (_pending != request) return;
                    _pending = null;
                    if (!owner._destroyed && owner.PlatformView.Url?.StartsWith("https://0.0.0.1/", StringComparison.Ordinal) == true && allowed == PermissionStatus.Granted)
                        request.Grant([global::Android.Webkit.PermissionRequest.ResourceAudioCapture]);
                    else request.Deny();
                }
                catch (Exception) { if (_pending == request) { _pending = null; request.Deny(); } }
            });
        }
        public override void OnPermissionRequestCanceled(global::Android.Webkit.PermissionRequest? request)
        { if (_pending == request) _pending = null; }
    }

    public bool PrintReceipt()
    {
        if (_destroyed || global::Microsoft.Maui.ApplicationModel.Platform.CurrentActivity?.GetSystemService(global::Android.Content.Context.PrintService)
            is not global::Android.Print.PrintManager manager) return false;
        const string title = "聊天片段见证记录";
        manager.Print(title,PlatformView.CreatePrintDocumentAdapter(title),new global::Android.Print.PrintAttributes.Builder().Build());
        return true;
    }

    protected override void DisconnectHandler(global::Android.Webkit.WebView view)
    {
        if (_destroyed) return;
        _destroyed = true;
        base.DisconnectHandler(view);
        // The detached page owns an IndexedDB connection and an exclusive browser lock.
        view.Destroy();
    }
}
