using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class BrowserCookieRecoveryTests
{
    [TestMethod]
    public async Task RealHttpIngressRecoversOversizedLegacyCookiesAndPreservesCurrentSession()
    {
        var listener = new TcpListener(IPAddress.Loopback,0); listener.Start();
        var port=((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        await using var host=await WorkspaceTestHost.StartAsync(preview:true,previewPort:port);
        using var client=new HttpClient(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false });
        var origin=$"http://127.0.0.1:{port}";
        using var login=await client.GetAsync(origin+"/__test/signin/alice");
        var session=login.Headers.GetValues("Set-Cookie").Single(cookie=>cookie.StartsWith("eshop.web.session=",StringComparison.Ordinal)).Split(';')[0];
        var obsolete=Enumerable.Range(0,18).Select(i=>$".AspNetCore.OpenIdConnect.Nonce.old{i}={new string('x',3000)}");
        using var request=new HttpRequestMessage(HttpMethod.Get,origin+"/messages/preview");
        request.Headers.Add("Cookie",session+"; "+string.Join("; ",obsolete)+"; .AspNetCore.CookiesC1=legacy; .AspNetCore.Identity.Application=preserved");
        using var result=await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK,result.StatusCode);
        var payload=await result.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.AreEqual("alice",payload.GetProperty("account").GetString());
        var expired=result.Headers.GetValues("Set-Cookie").ToArray();
        Assert.IsTrue(expired.Any(cookie=>cookie.StartsWith(".AspNetCore.OpenIdConnect.Nonce.old0=")));
        Assert.IsFalse(expired.Any(cookie=>cookie.StartsWith(".AspNetCore.Identity.Application=")));
        Assert.IsFalse(expired.Any(cookie=>cookie.StartsWith("eshop.web.session=")));
        using var rejected=new HttpRequestMessage(HttpMethod.Get,origin+"/");
        rejected.Headers.Add("Cookie","unrelated="+new string('x',40000));
        using var oversized=await client.SendAsync(rejected);
        Assert.AreEqual(HttpStatusCode.RequestHeaderFieldsTooLarge,oversized.StatusCode);
        // Reproduce the browser's many-cookie failure at the HTTP transport, not just a TestServer.
        using var tcp = new TcpClient(); await tcp.ConnectAsync(IPAddress.Loopback,port);
        var rawRequest = "GET / HTTP/1.1\r\nHost: 127.0.0.1:"+port+"\r\nConnection: close\r\n" +
            string.Concat(Enumerable.Range(0,166).Select(i=>$"Cookie: .AspNetCore.OpenIdConnect.Nonce.old{i}=stale\r\n")) + "\r\n";
        await tcp.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes(rawRequest));
        using var reader = new StreamReader(tcp.GetStream());
        Assert.Contains("200", (await reader.ReadLineAsync())!);
    }
}
