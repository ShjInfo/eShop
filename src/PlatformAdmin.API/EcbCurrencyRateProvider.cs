using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using eShop.CurrencyDisplay;

namespace eShop.PlatformAdmin.API;

public sealed class EcbCurrencyRateProvider(IHttpClientFactory clients,TimeProvider? timeProvider=null)
{
    public const string SourceUrl="https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml";
    public async Task<LatestCurrencyRates> FetchAsync(FetchCurrencyRates request,CancellationToken ct)
    {
        if(request.CurrencyCodes is null||request.CurrencyCodes.Length is <1 or >100)throw new ShopRegistrationException("请选择 1 至 100 个币种获取汇率。",400);
        var codes=request.CurrencyCodes.Select(x=>x?.Trim().ToUpperInvariant()).ToList();
        if(codes.Any(x=>x is null||x.Length!=3||!Regex.IsMatch(x,"^[A-Z]{3}$")))throw new ShopRegistrationException("请先填写有效的三个字母币种代码。",400);
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var client=clients.CreateClient("CurrencyReferenceRates");
            using var response=await client.GetAsync(SourceUrl,HttpCompletionOption.ResponseHeadersRead,timeout.Token);response.EnsureSuccessStatusCode();
            await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token);
            using var reader=XmlReader.Create(stream,new XmlReaderSettings{Async=true,DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=262144});
            var document=await XDocument.LoadAsync(reader,LoadOptions.None,timeout.Token);
            var cube=document.Descendants().SingleOrDefault(x=>x.Name.LocalName=="Cube"&&x.Attribute("time") is not null)??throw new InvalidDataException();
            if(!DateOnly.TryParseExact((string?)cube.Attribute("time"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))throw new InvalidDataException();
            var now=(timeProvider??TimeProvider.System).GetUtcNow();var today=DateOnly.FromDateTime(now.UtcDateTime);
            if(date>today.AddDays(1)||date<today.AddDays(-10))throw new InvalidDataException();
            var euroRates=new Dictionary<string,decimal>(StringComparer.Ordinal){{"EUR",1m}};
            foreach(var row in cube.Elements().Where(x=>x.Name.LocalName=="Cube"))
            {
                var code=(string?)row.Attribute("currency");
                if(code is null||code.Length!=3||!Regex.IsMatch(code,"^[A-Z]{3}$")
                    ||!decimal.TryParse((string?)row.Attribute("rate"),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var rate)||rate<=0||!euroRates.TryAdd(code,rate))throw new InvalidDataException();
            }
            if(!euroRates.TryGetValue("CNY",out var cny))throw new InvalidDataException();
            var rates=new List<CurrencyRateValue>();var missing=new List<string>();
            foreach(var code in codes.Append("CNY").Distinct(StringComparer.Ordinal))
            {
                if(!euroRates.TryGetValue(code!,out var euro)){missing.Add(code!);continue;}
                var value=decimal.Round(euro/cny,8,MidpointRounding.AwayFromZero);
                if(value<=0||value>100000000)throw new InvalidDataException();
                rates.Add(new(code!,value));
            }
            return new("欧洲央行 ECB", "CNY",date,now,rates,missing);
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or XmlException or InvalidDataException or InvalidOperationException or OverflowException or IOException)
        {throw new ShopRegistrationException("最新汇率暂时无法获取，或数据日期、内容无效。请稍后重试，也可继续手动编辑；原有汇率未更改。",503);}
    }
}
