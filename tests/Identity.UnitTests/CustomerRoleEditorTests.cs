using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using eShop.Identity.API.Controllers;
using eShop.Identity.API.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

public sealed partial class UnifiedAuthenticationTests
{
    private static async Task<HttpResponseMessage> RoleRequest(string id,string token,CustomerRolesChange? change=null)
    {
        using var request=new HttpRequestMessage(change is null?HttpMethod.Get:HttpMethod.Put,$"/api/identity/admin/customers/{id}/roles");
        request.Headers.Authorization=new("Bearer",token);if(change is not null)request.Content=JsonContent.Create(change);
        return await _client.SendAsync(request);
    }
    [TestMethod]
    public async Task CustomerRoleEditorGrantsMultipleRolesRevokesOldSessionsAndAuditsWithoutDuplicateRetries()
    {
        var (adminId,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,name,_,_)=await CreateUser();var old=await Login(name);
        using(var denied=await RoleRequest(id,old.AccessToken))Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        using(var denied=await RoleRequest(id,old.AccessToken,new(["Registered","ShopAdministrator"],["Registered"],"越权")))Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        using(var get=await RoleRequest(id,admin.AccessToken))
        {Assert.AreEqual(HttpStatusCode.OK,get.StatusCode);var data=(await get.Content.ReadFromJsonAsync<CustomerRoleEditor>())!;CollectionAssert.AreEqual(new[]{"Registered"},data.Roles);Assert.IsTrue(data.Options.Contains("ShopAdministrator"));}
        var grant=new CustomerRolesChange(["Registered","ShopAdministrator"],["Registered"],"任职确认");
        using(var save=await RoleRequest(id,admin.AccessToken,grant))Assert.AreEqual(HttpStatusCode.OK,save.StatusCode,await save.Content.ReadAsStringAsync());
        using(var retry=await RoleRequest(id,admin.AccessToken,grant))Assert.AreEqual(HttpStatusCode.OK,retry.StatusCode);
        using(var request=new HttpRequestMessage(HttpMethod.Get,"/api/identity/auth/context"))
        {request.Headers.Authorization=new("Bearer",old.AccessToken);using var denied=await _client.SendAsync(request);Assert.AreEqual(HttpStatusCode.Unauthorized,denied.StatusCode);}
        using(var stale=await RoleRequest(id,admin.AccessToken,new(["Registered"],["Registered"],"旧窗口")))Assert.AreEqual(HttpStatusCode.Conflict,stale.StatusCode);
        using(var remove=await RoleRequest(id,admin.AccessToken,new(["Registered"],["Registered","ShopAdministrator"],"解除任职")))Assert.AreEqual(HttpStatusCode.OK,remove.StatusCode);
        await using var scope=_app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var logs=await db.AccountSecurityEvents.Where(x=>x.UserId==id&&x.Kind=="customer_roles_changed").ToArrayAsync();
        Assert.HasCount(2,logs);Assert.IsTrue(logs.All(x=>x.ActorUserId==adminId));Assert.IsTrue(logs.Any(x=>System.Text.Json.JsonDocument.Parse(x.Details).RootElement.GetProperty("Reason").GetString()=="任职确认"));
        Assert.AreEqual(2,await db.SystemLogs.CountAsync(x=>x.ShortMessage.Contains(name)&&x.PersonId==adminId));
    }
    [TestMethod]
    public async Task CustomerRoleEditorRejectsMissingBaseGuestForgedRoleAndSelfDemotionWithoutChanges()
    {
        var (adminId,adminName,_,_)=await CreateUser("PlatformAdministrators");var admin=await Login(adminName);
        var (id,_,_,_)=await CreateUser();
        foreach(var roles in new[]{new[]{"ShopAdministrator"},new[]{"Registered","Guests"},new[]{"Registered","CommunityCaptains"},new[]{"Registered","UnknownRole"}})
        {using var denied=await RoleRequest(id,admin.AccessToken,new(roles,["Registered"],"不合法变更"));Assert.AreEqual(HttpStatusCode.BadRequest,denied.StatusCode);}
        using(var self=await RoleRequest(adminId,admin.AccessToken,new(["Registered"],["Registered","PlatformAdministrators"],"撤销自己")))Assert.AreEqual(HttpStatusCode.BadRequest,self.StatusCode);
        using var get=await RoleRequest(id,admin.AccessToken);var data=(await get.Content.ReadFromJsonAsync<CustomerRoleEditor>())!;
        CollectionAssert.AreEqual(new[]{"Registered"},data.Roles);
    }
}
