namespace eShop.ClientApp.Views;

// One storefront identity layout for customer chrome, operations and the decoration preview.
public sealed class ShopBrandView : ContentView
{
    public static readonly BindableProperty LogoProperty = BindableProperty.Create(nameof(Logo), typeof(ImageSource), typeof(ShopBrandView), null, propertyChanged: Changed);
    public static readonly BindableProperty ShopNameProperty = BindableProperty.Create(nameof(ShopName), typeof(string), typeof(ShopBrandView), "", propertyChanged: Changed);
    private readonly Image _image = new() { Aspect = Aspect.AspectFill };
    private readonly Label _name = new() { FontSize = 16, FontAttributes = FontAttributes.Bold, VerticalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.TailTruncation };
    public ImageSource Logo { get => (ImageSource)GetValue(LogoProperty); set => SetValue(LogoProperty, value); }
    public string ShopName { get => (string)GetValue(ShopNameProperty); set => SetValue(ShopNameProperty, value); }
    public ShopBrandView()
    {
        var desktop = DeviceInfo.Idiom == DeviceIdiom.Desktop;
        WidthRequest = desktop ? 180 : 132;
        HeightRequest = desktop ? 44 : 40;
        HorizontalOptions = LayoutOptions.Start;
        VerticalOptions = LayoutOptions.Center;
        _name.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#172B3A"), Colors.White);
        Content = new Grid { IsClippedToBounds = true, Children = { _image, _name } };
        Update();
    }
    private static void Changed(BindableObject view, object oldValue, object newValue) => ((ShopBrandView)view).Update();
    private void Update()
    {
        _image.Source = Logo;
        _image.IsVisible = Logo is not null;
        _name.Text = ShopName;
        _name.IsVisible = Logo is null;
        SemanticProperties.SetDescription(this, ShopName);
        ToolTipProperties.SetText(this, ShopName);
    }
}
