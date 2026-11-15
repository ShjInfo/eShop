using System.Net;
using System.Text;
using eShop.CurrencyDisplay;
using eShop.PlatformAdmin.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class EcbCurrencyRateProviderTests
{
    public const string Feed="""
        <gesmes:Envelope xmlns:gesmes="http://www.gesmes.org/xml/2002-08-01" xmlns="http://www.ecb.int/vocabulary/2002-08-01/eurofxref">
        <Cube><Cube time="2026-11-06"><Cube currency="USD" rate="1.2"/><Cube currency="CNY" rate="8"/><Cube currency="HKD" rate="9"/><Cube currency="JPY" rate="160"/></Cube></Cube></gesmes:Envelope>
        """;
    public static EcbCurrencyRateProvider CreateForTests(string xml=Feed,HttpStatusCode status=HttpStatusCode.OK)=>new(new Factory(xml,status),new Clock());
    [TestMethod]
    public async Task LatestRatesConvertEuroFeedToCnyAndIdentifyMissingCurrencies()
    {
        var result=await CreateForTests().FetchAsync(new(["usd","EUR","HKD","JPY","ZZZ","USD"]),CancellationToken.None);
        Assert.AreEqual("CNY",result.BaseCurrency);Assert.AreEqual(new DateOnly(2026,11,6),result.RateDate);
        Assert.AreEqual(0.15m,result.Rates.Single(x=>x.Code=="USD").Rate);Assert.AreEqual(0.125m,result.Rates.Single(x=>x.Code=="EUR").Rate);
        Assert.AreEqual(1.125m,result.Rates.Single(x=>x.Code=="HKD").Rate);Assert.AreEqual(20m,result.Rates.Single(x=>x.Code=="JPY").Rate);
        Assert.AreEqual(1m,result.Rates.Single(x=>x.Code=="CNY").Rate);CollectionAssert.AreEqual(new[]{"ZZZ"},result.MissingCurrencies);
        Assert.HasCount(5,result.Rates);
    }
    [TestMethod]
    public async Task InvalidStaleAndUnavailableFeedsCannotSupplyRates()
    {
        foreach(var xml in new[]{"<html>Unavailable</html>",Feed.Replace("2026-11-06","2026-01-01"),Feed.Replace("2026-11-06","2026-12-01"),
            Feed.Replace("currency=\"CNY\"","currency=\"ABC\""),Feed.Replace("rate=\"8\"","rate=\"0\""),Feed.Replace("rate=\"1.2\"","rate=\"-1\""),
            Feed.Replace("</Cube></Cube>","<Cube currency=\"CNY\" rate=\"8\"/></Cube></Cube>"),"<!DOCTYPE root [<!ENTITY sample 'invalid'>]><root>&sample;</root>"})
        {Assert.AreEqual(503,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>CreateForTests(xml).FetchAsync(new(["USD"]),CancellationToken.None))).StatusCode);}
        Assert.AreEqual(503,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>CreateForTests(status:HttpStatusCode.ServiceUnavailable).FetchAsync(new(["USD"]),CancellationToken.None))).StatusCode);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>CreateForTests().FetchAsync(new(["USD;DROP"]),CancellationToken.None))).StatusCode);
        Assert.AreEqual(400,(await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>CreateForTests().FetchAsync(new([]),CancellationToken.None))).StatusCode);
    }
    private sealed class Clock:TimeProvider{public override DateTimeOffset GetUtcNow()=>new(2026,11,8,8,0,0,TimeSpan.Zero);}
    private sealed class Factory(string xml,HttpStatusCode status):IHttpClientFactory
    {
        public HttpClient CreateClient(string name){Assert.AreEqual("CurrencyReferenceRates",name);return new(new Handler(xml,status));}
    }
    private sealed class Handler(string xml,HttpStatusCode status):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.AreEqual(EcbCurrencyRateProvider.SourceUrl,request.RequestUri!.AbsoluteUri);Assert.IsNull(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(status){Content=new StringContent(xml,Encoding.UTF8,"text/xml")});
        }
    }
}
