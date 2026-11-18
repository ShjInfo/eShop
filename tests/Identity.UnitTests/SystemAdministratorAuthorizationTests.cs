using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

[TestClass]
public sealed class SystemAdministratorAuthorizationTests
{
    [TestMethod]
    [DataRow(false,true,false)]
    [DataRow(true,false,false)]
    [DataRow(true,true,true)]
    public async Task PlatformManagementRequiresBothRoleAndScope(bool role,bool scope,bool allowed)
    {
        var services=new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(options=>options.AddPolicy("PlatformAdmin",SystemAdministrator.ConfigurePolicy));
        using var provider=services.BuildServiceProvider();
        var claims=new List<Claim>{new("sub","registered-user"),new(ClaimTypes.Role,"Registered")};
        if(role)claims.Add(new(ClaimTypes.Role,"PlatformAdministrators"));
        if(scope)claims.Add(new("scope","platform-admin"));
        var result=await provider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(new ClaimsPrincipal(new ClaimsIdentity(claims,"test")),null,"PlatformAdmin");
        Assert.AreEqual(allowed,result.Succeeded);
    }
}
