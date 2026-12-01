using System.Net;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using eShop.Identity.API.Services;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

[TestClass]
public sealed class MessagingRuntimeHardeningTests
{
    [TestMethod]
    public void PosCredentialRotationRequiresCurrentOrExplicitUnexpiredPreviousSecret()
    {
        var current=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var old=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var now=DateTimeOffset.UtcNow;var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            {["PosCustomerLookup:Key"]=current,["PosCustomerLookup:PreviousKey"]=old}).Build();
        Assert.IsTrue(PosCustomerServiceCredential.Matches(config,current,now));Assert.IsFalse(PosCustomerServiceCredential.Matches(config,old,now));
        config["PosCustomerLookup:PreviousKeyExpiresOnUtc"]=now.AddMinutes(30).ToString("O");
        Assert.IsTrue(PosCustomerServiceCredential.Matches(config,old,now));Assert.IsFalse(PosCustomerServiceCredential.Matches(config,old,now.AddMinutes(30)));
        Assert.IsFalse(PosCustomerServiceCredential.Matches(config,"invalid",now));Assert.IsFalse(PosCustomerServiceCredential.Matches(config,new string('x',513),now));
        config["PosCustomerLookup:Key"]=null;config["Identity:IntrospectionSecret"]=current;
        Assert.IsTrue(PosCustomerServiceCredential.Matches(config,PosCustomerServiceCredential.Get(config)!,now));
    }

    [TestMethod]
    public async Task PosLimitUsesConnectionAddressAndBoundsAllClientsWithoutLimitingOtherIdentityRoutes()
    {
        await using var services=new ServiceCollection().AddLogging().AddPosCustomerTrafficProtection().BuildServiceProvider();
        var limiter=services.GetRequiredService<IOptions<RateLimiterOptions>>().Value.GlobalLimiter!;
        DefaultHttpContext Request(int ip,string path="/api/identity/internal/pos-customer")
        {var c=new DefaultHttpContext();c.Request.Path=path;c.Connection.RemoteIpAddress=IPAddress.Parse("192.0.2."+ip);return c;}
        for(var ip=1;ip<=5;ip++)for(var n=0;n<120;n++){using var lease=limiter.AttemptAcquire(Request(ip));Assert.IsTrue(lease.IsAcquired);}
        var forged=Request(1);forged.Request.Headers["X-Forwarded-For"]="198.51.100.1";
        using(var lease=limiter.AttemptAcquire(forged))Assert.IsFalse(lease.IsAcquired);
        using(var lease=limiter.AttemptAcquire(Request(6)))Assert.IsFalse(lease.IsAcquired,"A new source cannot bypass the service budget.");
        using(var lease=limiter.AttemptAcquire(Request(1,"/Account/Login")))Assert.IsTrue(lease.IsAcquired);
    }

    [TestMethod]
    public async Task ContactDiscoveryReadinessChecksRealNodeAndRejectsMissingExecutable()
    {
        var env=new RuntimeEnvironment();var config=new ConfigurationBuilder().Build();
        var normal=new ContactDiscoveryRuntime(config,env);Assert.IsTrue(normal.Ready);Assert.IsTrue(await normal.ProbeAsync());
        var missing=new ContactDiscoveryRuntime(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            {["ContactDiscovery:NodeExecutable"]=Path.Combine(Path.GetTempPath(),"missing-node-"+Guid.NewGuid()+".exe")}).Build(),env);
        Assert.IsFalse(await missing.ProbeAsync());Assert.IsFalse(await missing.ProbeAsync(),"Unavailable probe result is cached until service restart.");
        var error=await Assert.ThrowsExactlyAsync<PasswordResetException>(()=>missing.RunAsync(new{action="setup"},CancellationToken.None));
        StringAssert.Contains(error.Message,"名片");
    }

    [TestMethod]
    public async Task ContactDiscoveryRejectsCorruptOrUnboundArtifactsBeforeExecutingNode()
    {
        var root=Path.Combine(AppContext.BaseDirectory,"psi-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root,"server.cjs"),"throw Error('This unverified script must never run');");
            foreach(var manifest in new[]{"{}","not-json","{\"outputs\":{\"server.cjs\":\"wrong-digest\"}}"})
            {
                await File.WriteAllTextAsync(Path.Combine(root,"manifest.json"),manifest);
                var runtime=new ContactDiscoveryRuntime(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
                    {["ContactDiscovery:RuntimeDirectory"]=root}).Build(),new RuntimeEnvironment());
                Assert.IsFalse(await runtime.ProbeAsync());
                await Assert.ThrowsExactlyAsync<PasswordResetException>(()=>runtime.RunAsync(new{action="setup"},CancellationToken.None));
            }
        }
        finally{Directory.Delete(root,true);}
    }

    private sealed class RuntimeEnvironment : IWebHostEnvironment
    {
        public string ApplicationName{get;set;}="Identity.Tests";public string EnvironmentName{get;set;}="Testing";
        public string ContentRootPath{get;set;}=AppContext.BaseDirectory;public string WebRootPath{get;set;}=AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();public IFileProvider WebRootFileProvider{get;set;}=new NullFileProvider();
    }
}
