using System.Text.Json;
using Microsoft.Maui.Handlers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace eShop.ClientApp.Views;

internal sealed class PrivateChatWindowsView(Func<string> context, Func<string, string, Task<string>> query, Action<string> report)
    : Microsoft.Maui.Controls.View
{
    public string GetContext() => context();
    public Task<string> QueryAsync(string action, string body) => query(action, body);
    public void Report(string issue) => report(issue);
}

internal sealed class PrivateChatWindowsHandler() : ViewHandler<PrivateChatWindowsView, WebView2>(ViewMapper)
{
    private const string Host = "private-chat.jieshanghui.invalid";
    private const string Page = "https://" + Host + "/native.html";
    private CoreWebView2? _core;
    private bool _disconnected;

    public bool PrintReceipt()
    {
        if (_disconnected || _core is null) return false;
        _core.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
        return true;
    }

    protected override WebView2 CreatePlatformView() => new() { AllowDrop = true };

    protected override void ConnectHandler(WebView2 view)
    {
        base.ConnectHandler(view);
        _disconnected = false;
        view.Loaded += Load;
    }

    private async void Load(object sender, RoutedEventArgs args)
    {
        if (sender is not WebView2 view) return;
        view.Loaded -= Load;
        try
        {
            // The virtual host and profile stay stable across application updates.
            var profile = Path.Combine(FileSystem.AppDataDirectory, "PrivateChatWebView");
            var assets = Path.Combine(AppContext.BaseDirectory, "privatechat");
            CoreWebView2EnvironmentOptions? options=null;
#if ESHOP_LISTING_ACCEPTANCE
            if(int.TryParse(Environment.GetEnvironmentVariable("ESHOP_NATIVE_WITNESS_DEBUG_PORT"),out var port)&&port is >= 1024 and <= 65535)
                options=new() {AdditionalBrowserArguments=$"--remote-debugging-port={port} --remote-debugging-address=127.0.0.1"};
#endif
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, profile, options);
            if (_disconnected) return;
            await view.EnsureCoreWebView2Async(environment);
            if (_disconnected) return;
            _core = view.CoreWebView2;
            _core.SetVirtualHostNameToFolderMapping(Host, assets, CoreWebView2HostResourceAccessKind.Deny);
            _core.Settings.AreDevToolsEnabled = false;
            _core.Settings.AreDefaultContextMenusEnabled = false;
            _core.Settings.IsWebMessageEnabled = true;
            _core.NavigationStarting += RestrictNavigation;
            _core.NewWindowRequested += BlockNewWindow;
            _core.WebMessageReceived += Receive;
            _core.Navigate(Page);
        }
        catch (Exception error)
        {
            if (!_disconnected) VirtualView.Report($"Windows 无法启动私密聊天组件（{error.HResult:X8}）。");
        }
    }

    private static void RestrictNavigation(CoreWebView2 sender,CoreWebView2NavigationStartingEventArgs args) =>
        args.Cancel = !string.Equals(args.Uri, Page, StringComparison.Ordinal);

    private static void BlockNewWindow(CoreWebView2 sender,CoreWebView2NewWindowRequestedEventArgs args) =>
        args.Handled = true;

    private async void Receive(CoreWebView2 source, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (_disconnected || !string.Equals(args.Source, Page, StringComparison.Ordinal)) return;
        var id = 0;
        try
        {
            var json = args.WebMessageAsJson;
            if (json.Length > 3 * 1024 * 1024) return;
            using var doc = JsonDocument.Parse(json);
            var payload = doc.RootElement;
            if (!payload.TryGetProperty("id", out var requestId) || !requestId.TryGetInt32(out id) || id <= 0) return;
            var method = payload.GetProperty("method").GetString();
            // Only explicitly local file-save requests may exceed the relay-sized bridge limit.
            if(json.Length>80*1024 && (method!="Query" || payload.GetProperty("action").GetString()!="attachment-save"))
                throw new InvalidOperationException("Private chat request too large.");
            var result = method switch
            {
                "Context" => VirtualView.GetContext(),
                "Query" => await VirtualView.QueryAsync(payload.GetProperty("action").GetString() ?? "",
                    payload.GetProperty("body").GetString() ?? ""),
                _ => throw new InvalidOperationException("Unknown private chat request.")
            };
            if (!_disconnected)
                source.PostWebMessageAsJson(JsonSerializer.Serialize(new {id, result}));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or OperationCanceledException or KeyNotFoundException)
        {
            if (id > 0 && !_disconnected)
                source.PostWebMessageAsJson(JsonSerializer.Serialize(new {id, error = "私密聊天连接已中断，请重新打开。"}));
        }
    }

    protected override void DisconnectHandler(WebView2 view)
    {
        if (_disconnected) return;
        _disconnected = true;
        view.Loaded -= Load;
        if (_core is not null)
        {
            _core.WebMessageReceived -= Receive;
            _core.NavigationStarting -= RestrictNavigation;
            _core.NewWindowRequested -= BlockNewWindow;
            _core = null;
        }
        view.Close();
        base.DisconnectHandler(view);
    }
}
