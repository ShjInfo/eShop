using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using eShop.Identity.API.Configuration;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

/// <summary>
/// 开发便利显式开关回归（WK-20261208-06）：默认关闭时重置端点 404、集成测试客户端不注册；
/// 显式开启后才可用。环境名不再充当功能开关。
/// </summary>
[TestClass]
public sealed class DevEndpointsSwitchTests
{
    [TestMethod]
    public void DevEndpointsDefaultOffAndExplicitOn()
    {
        var off = WebApplication.CreateBuilder();
        Assert.IsFalse(off.Configuration.DevEndpointsEnabled());
        off.Configuration["ESHOP:ENABLE_DEV_ENDPOINTS"] = "true";
        Assert.IsTrue(off.Configuration.DevEndpointsEnabled());
    }

    [TestMethod]
    public void IntegrationClientOnlyRegisteredWhenSwitchOn()
    {
        var off = WebApplication.CreateBuilder();
        Assert.IsFalse(Config.GetClients(off.Configuration).Any(c => c.ClientId == "identity-integration"));
        off.Configuration["ESHOP:ENABLE_DEV_ENDPOINTS"] = "true";
        Assert.IsTrue(Config.GetClients(off.Configuration).Any(c => c.ClientId == "identity-integration"));
    }

    [TestMethod]
    public async Task ResetEndpointReturns404UnlessSwitchOn()
    {
        // 环境名保持默认（Production）：开关关闭时动作必须返回 404，不触碰用户存储。
        var offConfig = WebApplication.CreateBuilder().Configuration;
        var offController = new eShop.Identity.API.Controllers.DevelopmentIdentityTestController(offConfig, null!, null!);
        Assert.IsInstanceOfType<Microsoft.AspNetCore.Mvc.NotFoundResult>(await offController.ResetUsers());

        // 显式开启后不再走 404 分支（未注入存储时允许抛依赖异常，证明开关已放行）。
        var onBuilder = WebApplication.CreateBuilder();
        onBuilder.Configuration["ESHOP:ENABLE_DEV_ENDPOINTS"] = "true";
        var onController = new eShop.Identity.API.Controllers.DevelopmentIdentityTestController(onBuilder.Configuration, null!, null!);
        try
        {
            var result = await onController.ResetUsers();
            Assert.IsNotInstanceOfType<Microsoft.AspNetCore.Mvc.NotFoundResult>(result);
        }
        catch (NullReferenceException)
        {
            // 开关已放行进入用户存储逻辑；最小主机未注入 UserManager，属预期。
        }
    }
}