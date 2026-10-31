using IdentityModel.Client;
using IdentityModel.OidcClient.Browser;
using IBrowser = IdentityModel.OidcClient.Browser.IBrowser;
#if WINDOWS
using System.Diagnostics;
using System.Net;
#endif

namespace eShop.ClientApp.Views;

public class MauiAuthenticationBrowser : IBrowser
{
    public async Task<BrowserResult> InvokeAsync(BrowserOptions options, CancellationToken cancellationToken = default)
    {
        try
        {
#if WINDOWS
            using var listener = new HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:7890/");
            listener.Start();
            Process.Start(new ProcessStartInfo(options.StartUrl) { UseShellExecute = true });
            var context = await listener.GetContextAsync().WaitAsync(cancellationToken);
            var bytes = System.Text.Encoding.UTF8.GetBytes("登录完成，请返回 ClientApp。");
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes, cancellationToken);
            context.Response.Close();
            return new BrowserResult { Response = context.Request.Url?.ToString(), ResultType = BrowserResultType.Success };
#else
            var result = await WebAuthenticator.Default.AuthenticateAsync(
                new Uri(options.StartUrl),
                new Uri(options.EndUrl));

            var url = new RequestUrl("maui://authcallback")
                .Create(new Parameters(result.Properties));

            return new BrowserResult { Response = url, ResultType = BrowserResultType.Success };
#endif
        }
        catch (TaskCanceledException)
        {
            return new BrowserResult { ResultType = BrowserResultType.UserCancel };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Authentication browser failed: {ex}");
            return new BrowserResult { ResultType = BrowserResultType.UserCancel, Error = ex.Message };
        }
    }
}
