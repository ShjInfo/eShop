using System.Net;
using System.Text.Json;
using eShop.PlatformAdmin.API;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class CommunityWeatherTests
{
    [TestMethod]
    public void HostMustBeDedicatedQWeatherDomainWithoutRedirectOrOtherHost()
    {
        Assert.IsTrue(QWeatherService.ValidHost("test.ab.qweatherapi.com"));
        foreach(var host in new[]{"api.qweather.com","localhost","example.com/qweatherapi.com","test.qweatherapi.com@evil.com","test.qweatherapi.com:8080","test.qweatherapi.com/path","test.qweatherapi.com#fragment","test.qweatherapi.com/"})Assert.IsFalse(QWeatherService.ValidHost(host),host);
    }
    [TestMethod]
    public async Task UnconfiguredWeatherDoesNotCallProviderAndConcurrentReadsShareCommunityCache()
    {
        var handler=new WeatherHandler();var clients=new Clients(handler);using var cache=new MemoryCache(new MemoryCacheOptions());
        var community=new NearestPlatformCommunity(Guid.NewGuid(),"测试小区",36.9,121.6,0);
        var missing=new QWeatherService(new ConfigurationBuilder().Build(),clients,cache);
        Assert.IsFalse((await missing.Read(community,CancellationToken.None)).Available);Assert.AreEqual(0,handler.Calls);
        var privateKey=new Ed25519PrivateKeyParameters(new SecureRandom());var pem="-----BEGIN PRIVATE KEY-----\n"+Convert.ToBase64String(PrivateKeyInfoFactory.CreatePrivateKeyInfo(privateKey).GetEncoded())+"\n-----END PRIVATE KEY-----";
        var path=Path.GetTempFileName();await File.WriteAllTextAsync(path,pem);
        try {
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"QWeather:ApiHost","test.qweatherapi.com"},{"QWeather:DeveloperId","developer"},{"QWeather:ProjectId","project"},{"QWeather:CredentialId","credential"},{"QWeather:PrivateKeyPath",path}}).Build();
        var service=new QWeatherService(config,clients,cache);
        var replies=await Task.WhenAll(Enumerable.Range(0,5).Select(_=>service.Read(community,CancellationToken.None)));
        Assert.AreEqual(1,handler.Calls);Assert.IsTrue(replies.All(x=>x.Available));Assert.AreEqual(4,replies.Count(x=>x.Cached));
        Assert.AreEqual("/weather/v1/current/36.90/121.60",handler.Uri!.AbsolutePath);
        Assert.DoesNotContain("test-credential",handler.Uri.ToString());Assert.IsTrue(handler.HasCredentialHeader);
        Assert.Contains("和风天气",replies[0].Attribution!);Assert.Contains("测试数据许可",replies[0].Attribution!);
        } finally {File.Delete(path);}
    }
    [TestMethod]
    public void OldOrFailedWeatherIsNotPresentedAsCurrent()
    {
        using var bad=JsonDocument.Parse("""{"code":"403"}""");Assert.IsFalse(QWeatherService.Parse(bad.RootElement,DateTimeOffset.UtcNow).Available);
        using var old=JsonDocument.Parse("""{"code":"200","now":{"obsTime":"2020-01-01T00:00:00+08:00","temp":"9","text":"晴","icon":"100"}}""");
        Assert.IsFalse(QWeatherService.Parse(old.RootElement,DateTimeOffset.UtcNow).Available);
    }
    [TestMethod]
    public void CurrentWeatherUsesV1CoordinatesUnitsAndPreservesAllAttributions()
    {
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(new{validTime=DateTimeOffset.UtcNow.ToString("O"),condition=new{text="少云",code="102"},temperature=new{value=9.2m,unit="°C"},feelsLike=new{value=8.1m,unit="°C"},humidity=.69m,wind=new{direction=new{compass="nw"},scale=3},metadata=new{attributions=new[]{"来源一","https://example.test/license"}}}));
        var weather=QWeatherService.Parse(json.RootElement,DateTimeOffset.UtcNow);
        Assert.IsTrue(weather.Available);Assert.AreEqual("9.2",weather.Temperature);Assert.AreEqual("69",weather.Humidity);Assert.AreEqual("西北风 3级",weather.Wind);Assert.Contains("https://example.test/license",weather.Attribution!);
    }
    [TestMethod]
    public void JwtUsesEd25519SignatureDeveloperProjectCredentialAndShortExpiry()
    {
        var key=new Ed25519PrivateKeyParameters(new SecureRandom());var pem="-----BEGIN PRIVATE KEY-----\n"+Convert.ToBase64String(PrivateKeyInfoFactory.CreatePrivateKeyInfo(key).GetEncoded())+"\n-----END PRIVATE KEY-----";
        var now=DateTimeOffset.UtcNow;var token=QWeatherJwtProvider.Create(pem,"developer","project","credential",now);var parts=token.Split('.');
        static byte[] Decode(string text)=>Convert.FromBase64String(text.Replace('-','+').Replace('_','/').PadRight((text.Length+3)/4*4,'='));
        using var header=JsonDocument.Parse(Decode(parts[0]));using var payload=JsonDocument.Parse(Decode(parts[1]));
        Assert.AreEqual("EdDSA",header.RootElement.GetProperty("alg").GetString());Assert.AreEqual("credential",header.RootElement.GetProperty("kid").GetString());
        Assert.AreEqual("developer",payload.RootElement.GetProperty("iss").GetString());Assert.AreEqual("project",payload.RootElement.GetProperty("sub").GetString());
        Assert.AreEqual(now.AddSeconds(-30).ToUnixTimeSeconds(),payload.RootElement.GetProperty("iat").GetInt64());Assert.AreEqual(now.AddMinutes(15).ToUnixTimeSeconds(),payload.RootElement.GetProperty("exp").GetInt64());
        var signer=new Ed25519Signer();signer.Init(false,key.GeneratePublicKey());var data=System.Text.Encoding.ASCII.GetBytes(parts[0]+"."+parts[1]);signer.BlockUpdate(data,0,data.Length);Assert.IsTrue(signer.VerifySignature(Decode(parts[2])));
    }
    private sealed class Clients(WeatherHandler handler):IHttpClientFactory { public HttpClient CreateClient(string name)=>new(handler,false); }
    private sealed class WeatherHandler:HttpMessageHandler
    {
        internal int Calls;internal Uri? Uri;internal bool HasCredentialHeader;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;Uri=request.RequestUri;HasCredentialHeader=request.Headers.Authorization?.Scheme=="Bearer"&&!request.Headers.Contains("X-QW-Api-Key");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code="200",now=new{obsTime=DateTimeOffset.UtcNow.ToString("O"),temp="9",text="晴",icon="100",feelsLike="8",windDir="北风",windScale="2",humidity="50"},refer=new{sources=new[]{"测试来源"},license=new[]{"测试数据许可"}}}))});
        }
    }
}
