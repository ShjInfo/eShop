using System.Text.Json;
using eShop.ClientApp.Services.Settings;

namespace ClientApp.UnitTests;

[TestClass]
public class BackendEndpointConfigurationTests
{
    private static BackendEndpointConfiguration Development => new()
    { Identity="https://{deviceHost}:5243", Gateway="http://{loopbackHost}:11632", Basket="http://{deviceHost}:5221" };

    [TestMethod]
    public void WindowsAndUsbDevicesUseLocalBackendWhileEmulatorsUseHostAlias()
    {
        var local=Development.Resolve(false,false);
        Assert.AreEqual("https://localhost:5243",local.Identity);
        Assert.AreEqual("http://127.0.0.1:11632",local.Gateway);
        Assert.AreEqual("http://localhost:5221",local.Basket);
        var emulator=Development.Resolve(true,false);
        Assert.AreEqual("https://10.0.2.2:5243",emulator.Identity);
        Assert.AreEqual("http://10.0.2.2:11632",emulator.Gateway);
        Assert.AreEqual("http://10.0.2.2:5221",emulator.Basket);
    }

    [TestMethod]
    public void PublisherOverridesWinAndIdentityPathIsPreserved()
    {
        var result=Development.Resolve(false,true,"https://example.test/identity/","https://api.example.test/","https://grpc.example.test/");
        Assert.AreEqual("https://example.test/identity",result.Identity);
        Assert.AreEqual("https://api.example.test",result.Gateway);
        Assert.AreEqual("https://grpc.example.test",result.Basket);
    }

    [TestMethod]
    [DataRow("http://example.test")]
    [DataRow("https://localhost:5243")]
    [DataRow("https://127.0.0.1:5243")]
    [DataRow("https://10.0.2.2:5243")]
    [DataRow("https://name:secret@example.test")]
    [DataRow("https://example.test/?token=example")]
    [DataRow("https://example.test/#fragment")]
    [DataRow("")]
    public void ProductionRejectsLocalOrInvalidEndpoints(string invalid)
    {
        var config=new BackendEndpointConfiguration { Identity=invalid,Gateway="https://api.example.test",Basket="https://grpc.example.test" };
        Assert.ThrowsExactly<InvalidDataException>(()=>config.Resolve(false,true));
    }

    [TestMethod]
    public void ProductionRejectsMockServices()
    {
        Assert.ThrowsExactly<InvalidDataException>(()=>(Development with {UseMocks=true}).Resolve(false,true));
    }

    [TestMethod]
    public void PackagedConfigurationIsReadableWithoutReflectionSerialization()
    {
        using var stream=typeof(SettingsService).Assembly.GetManifestResourceStream("eShop.ClientApp.Backend.json");
        Assert.IsNotNull(stream);
        var config=JsonSerializer.Deserialize(stream,BackendEndpointJson.Default.BackendEndpointConfiguration)!;
        Assert.IsFalse(config.UseMocks);
#if DEBUG
        Assert.AreEqual("http://127.0.0.1:11632",config.Resolve(false,false).Gateway);
#else
        Assert.AreEqual("https://m.jieshanghui.cn",config.Resolve(false,true).Gateway);
#endif
    }

    [TestMethod]
    public void PackagedSettingsCannotBeChangedByOldRuntimeAddressOrMockAssignments()
    {
        var settings=new SettingsService();
        settings.GatewayCatalogEndpointBase="http://127.0.0.1:11636";
        settings.GatewayOrdersEndpointBase="http://127.0.0.1:11636";
        settings.IdentityEndpointBase="https://localhost:56600";
        settings.GatewayBasketEndpointBase="http://127.0.0.1:9999";
        settings.UseMocks=true;
        Assert.AreEqual(LocalBackendEndpoints.Gateway,settings.GatewayCatalogEndpointBase);
        Assert.AreEqual(LocalBackendEndpoints.Gateway,settings.GatewayOrdersEndpointBase);
        Assert.AreEqual(LocalBackendEndpoints.Identity,settings.IdentityEndpointBase);
        Assert.AreEqual(LocalBackendEndpoints.Basket,settings.GatewayBasketEndpointBase);
        Assert.IsFalse(settings.UseMocks);
        Assert.AreNotEqual("http://127.0.0.1:11636",settings.GatewayCatalogEndpointBase);
    }
}
