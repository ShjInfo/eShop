using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    [DataRow(500,503,"身份服务暂时异常")]
    [DataRow(503,503,"身份服务暂时异常")]
    [DataRow(404,503,"身份服务暂时异常")]
    [DataRow(400,400,"有效注册客户")]
    [DataRow(409,409,"身份关联异常")]
    [DataRow(401,401,"登录凭据")]
    [DataRow(403,403,"平台管理权限")]
    public async Task ResolutionFailureDistinguishesServiceAccountAndActorErrors(int upstream,int expected,string message)
    {
        var actor=await OwnerAsync();
        await using var connection=new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("""
            INSERT INTO dbo.PersonRoles SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='PlatformAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@actor ON CONFLICT DO NOTHING;
            """,new{actor});
        var pending=await Repository.SubmitApplicationAsync(Guid.NewGuid().ToString(),Submit(),CancellationToken.None);
        using var handler=new FailedOwnerIdentity((HttpStatusCode)upstream);
        await using var app=await TestAppAsync(handler);
        using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-User","registered");client.DefaultRequestHeaders.Add("X-Test-Person",actor.ToString());
        client.DefaultRequestHeaders.Authorization=new("Bearer","admin-test-token");
        var response=await client.PostAsJsonAsync($"/api/platform/shop-applications/{pending.Id}/approve",new ReviewShopApplicationRequest(Shop(Guid.NewGuid()),"通过"));
        Assert.AreEqual((HttpStatusCode)expected,response.StatusCode);
        var body=await response.Content.ReadAsStringAsync();
        Assert.Contains(message,body);Assert.DoesNotContain("private-server-stack",body);
        Assert.AreEqual((byte)0,(await Repository.GetApplicationAsync(pending.Id,CancellationToken.None)).Status);
    }
    private sealed class FailedOwnerIdentity(HttpStatusCode status):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            =>Task.FromResult(new HttpResponseMessage(status){Content=new StringContent("private-server-stack")});
    }
}
