using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.PlatformBilling;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]
    public async Task PlatformOpeningRequiresAuthorityAndBalancesAndPreservesConfirmedRecord()
    {
        var ct=CancellationToken.None;
        var admin=await OwnerAsync();
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("""
            INSERT INTO dbo.PersonRoles(Person_Id,CustomerRole_Id)
            SELECT p.id,r.id FROM dbo.Person p CROSS JOIN dbo.CustomerRole r
            WHERE p.PersonGuid=@admin AND r.SystemName='PlatformAdministrators' ON CONFLICT DO NOTHING;
            UPDATE platform_finance.account_set SET legal_name='Opening fixture',confirmed_by=@admin,confirmed_at=now() WHERE id=1;
            """,new{admin});
        await using var app=await TestAppAsync(governance:true,feeReport:true);
        using var client=app.GetTestClient();
        const string path="/api/platform/fee-report/accounting/opening";
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync(path,ct)).StatusCode);
        GovernanceIdentity(client,"customer","opening-customer");
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync(path,ct)).StatusCode);
        GovernanceIdentity(client,"shop-platform-admin","opening-admin");
        client.DefaultRequestHeaders.Add("X-Test-Person",admin.ToString());
        client.DefaultRequestHeaders.Authorization=new("Bearer","fixture");
        var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var input=new PlatformOpeningInput(0,today,100,200,50,20,0,0,330);
        Assert.AreEqual(HttpStatusCode.NoContent,(await client.PostAsJsonAsync(path,input,ct)).StatusCode);
        var draft=await client.GetFromJsonAsync<PlatformOpeningStatus>(path,ct);
        Assert.IsFalse(draft!.Record!.Confirmed);
        Assert.AreEqual(today.ToDateTime(TimeOnly.MinValue), draft.Record.OpeningDate);
        Assert.AreEqual(HttpStatusCode.Conflict,(await client.PostAsJsonAsync(path,input with{Revision=1,Equity=1,Confirm=true},ct)).StatusCode);
        var confirm=input with{Revision=1,Confirm=true};
        Assert.AreEqual(HttpStatusCode.NoContent,(await client.PostAsJsonAsync(path,confirm,ct)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent,(await client.PostAsJsonAsync(path,confirm,ct)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict,(await client.PostAsJsonAsync(path,confirm with{Cash=101,Equity=331},ct)).StatusCode);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM platform_finance.opening_record WHERE confirmed"));
        var saved=await client.GetFromJsonAsync<PlatformOpeningStatus>(path,ct);
        Assert.AreEqual(admin,saved!.Record!.Actor);
        Assert.AreEqual(100m,saved.Record.Cash);
    }
}
