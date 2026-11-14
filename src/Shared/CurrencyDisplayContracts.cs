namespace eShop.CurrencyDisplay;

// Rates are units of the target currency per one CNY. Stored prices are unchanged.
public sealed record DisplayCurrency(string Code,string Name,string Symbol,decimal Rate,int DecimalPlaces,bool Enabled);
public sealed record CurrencyDisplayConfiguration(long Revision,string BaseCurrency,string PlatformCurrency,List<DisplayCurrency> Currencies);
public sealed record SaveCurrencyDisplay(long Revision,string PlatformCurrency,List<DisplayCurrency> Currencies);
public sealed record ShopCurrencyDisplay(int ShopId,string CurrencyCode,CurrencyDisplayConfiguration Configuration,bool UsesPlatformDefault=false);
public sealed record SelectShopCurrency(string CurrencyCode);
public sealed record FetchCurrencyRates(string[] CurrencyCodes);
public sealed record CurrencyRateValue(string Code,decimal Rate);
public sealed record LatestCurrencyRates(string Source,string BaseCurrency,DateOnly RateDate,DateTimeOffset FetchedAtUtc,List<CurrencyRateValue> Rates,List<string> MissingCurrencies);

public static class CommonDisplayCurrencies
{
    public static IReadOnlyList<DisplayCurrency> Presets {get;}=Array.AsReadOnly(new DisplayCurrency[]
    {
        new("USD","美元","$",0,2,false),new("EUR","欧元","€",0,2,false),
        new("HKD","港币","HK$",0,2,false),new("JPY","日元","¥",0,0,false),
        new("GBP","英镑","£",0,2,false),new("AUD","澳大利亚元","A$",0,2,false),
        new("CAD","加拿大元","C$",0,2,false),new("SGD","新加坡元","S$",0,2,false),
        new("CHF","瑞士法郎","CHF",0,2,false),new("KRW","韩元","₩",0,0,false)
    });
}

public static class CurrencyDisplayMath
{
    public static decimal Convert(decimal amount,string source,string target,CurrencyDisplayConfiguration config)
    {
        var from=config.Currencies.SingleOrDefault(x=>x.Code==source)??throw new InvalidOperationException($"未配置币种 {source} 的汇率。");
        var to=config.Currencies.SingleOrDefault(x=>x.Code==target&&x.Enabled)??throw new InvalidOperationException($"显示币种 {target} 未启用。");
        if(from.Rate<=0||to.Rate<=0)throw new InvalidOperationException("币种汇率无效。");
        return checked(amount/from.Rate*to.Rate);
    }
}
