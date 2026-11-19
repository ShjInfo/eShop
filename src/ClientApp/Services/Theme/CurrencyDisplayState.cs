using System.Globalization;
using eShop.CurrencyDisplay;
using Microsoft.Maui.Controls.Xaml;

namespace eShop.ClientApp.Services.Theme;

public sealed class CurrencyDisplayState:ObservableObject
{
    public static CurrencyDisplayState Current {get;}=new();
    public CurrencyDisplayConfiguration Configuration {get;private set;}=new(0,"CNY","CNY",[new("CNY","人民币","¥",1,2,true)]);
    public string CurrencyCode {get;private set;}="CNY";
    public int? ShopId {get;private set;}
    public int? LastShopId {get;private set;}
    public long Revision {get;private set;}
    private bool _unavailable;
    public string Caption=>$"显示币种：{CurrencyCode}"+(_unavailable?"（配置加载失败，暂以基础币种显示）":"");
    public void Apply(CurrencyDisplayConfiguration config,string code,int? shopId=null)
    {
        if(!config.Currencies.Any(x=>x.Code==code&&x.Enabled))throw new InvalidOperationException("显示币种未启用。");
        _unavailable=false;Configuration=config;CurrencyCode=code;ShopId=shopId;if(shopId.HasValue)LastShopId=shopId;
        Revision++;OnPropertyChanged(nameof(Revision));OnPropertyChanged(nameof(Caption));
    }
    public void UseBaseFallback(){Apply(Configuration,"CNY");_unavailable=true;OnPropertyChanged(nameof(Caption));}
    public string Format(decimal amount,string source="CNY",bool edit=false)
    {
        var currency=Configuration.Currencies.Single(x=>x.Code==CurrencyCode);
        var converted=CurrencyDisplayMath.Convert(amount,source,CurrencyCode,Configuration);
        var text=decimal.Round(converted,currency.DecimalPlaces,MidpointRounding.AwayFromZero).ToString((edit?"F":"N")+currency.DecimalPlaces,CultureInfo.CurrentCulture);
        return edit?text:$"{currency.Code} {currency.Symbol}{text}";
    }
    public decimal ToBase(decimal amount)=>CurrencyDisplayMath.Convert(amount,CurrencyCode,"CNY",Configuration);
}

[ContentProperty(nameof(Path))]
public sealed class MoneyExtension:IMarkupExtension<BindingBase>
{
    public string Path {get;set;}
    public string Prefix {get;set;}="";
    public bool Edit {get;set;}
    public MoneyDisplayPart Part {get;set;}
    public string SourceCurrencyPath {get;set;}
    public Type CurrencyAncestorType {get;set;}
    public BindingBase ProvideValue(IServiceProvider serviceProvider)
    {
        var binding=new MultiBinding{Mode=Edit?BindingMode.TwoWay:BindingMode.OneWay,Converter=new MoneyConverter(Edit,Prefix,Part)};
        binding.Bindings.Add(new Binding(Path,mode:Edit?BindingMode.TwoWay:BindingMode.OneWay));
        binding.Bindings.Add(new Binding(nameof(CurrencyDisplayState.Revision),source:CurrencyDisplayState.Current,mode:BindingMode.OneWay));
        if(SourceCurrencyPath is not null)binding.Bindings.Add(new Binding(SourceCurrencyPath,mode:BindingMode.OneWay,
            source:CurrencyAncestorType is null?null:new RelativeBindingSource(RelativeBindingSourceMode.FindAncestorBindingContext,CurrencyAncestorType)));
        return binding;
    }
    object IMarkupExtension.ProvideValue(IServiceProvider serviceProvider)=>ProvideValue(serviceProvider);
}
public enum MoneyDisplayPart { Full, Amount, Symbol, CurrencyCode }

public sealed class MoneyConverter(bool edit=false,string prefix="",MoneyDisplayPart part=MoneyDisplayPart.Full):IMultiValueConverter
{
    public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
    {
        if(values.Length==0||values[0] is null||values[0]==BindableProperty.UnsetValue)return "";
        if(values.Length>2&&(values[2] is not string sourceCode||string.IsNullOrWhiteSpace(sourceCode)))return "";
        if(!decimal.TryParse(System.Convert.ToString(values[0],CultureInfo.CurrentCulture),out var amount))return values[0];
        try
        {
            var state=CurrencyDisplayState.Current;
            var formatted=state.Format(amount,values.Length>2?values[2] as string??"CNY":"CNY",edit||part==MoneyDisplayPart.Amount);
            return prefix+(part switch
            {
                MoneyDisplayPart.Symbol=>state.Configuration.Currencies.Single(row=>row.Code==state.CurrencyCode).Symbol,
                MoneyDisplayPart.CurrencyCode=>state.CurrencyCode,
                _=>formatted
            });
        }
        catch(InvalidOperationException ex){return ex.Message;}
        catch(OverflowException){return "金额超出显示范围。";}
    }
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)
    {
        if(!edit)return targetTypes.Select(_=>Binding.DoNothing).ToArray();
        var input=value as string??"";
        object result;
        var numeric=targetTypes.Length>0&&(targetTypes[0]==typeof(decimal)||targetTypes[0]==typeof(decimal?));
        try
        {
            if(decimal.TryParse(input,out var amount))
            {var basis=decimal.Round(CurrencyDisplayState.Current.ToBase(amount),4,MidpointRounding.AwayFromZero);result=numeric?basis:basis.ToString(CultureInfo.CurrentCulture);}
            else result=numeric?Binding.DoNothing:input;
        }
        catch(OverflowException){result=numeric?Binding.DoNothing:"金额超出范围";}
        return [result,Binding.DoNothing];
    }
}
