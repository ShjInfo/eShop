using eShop.ClientApp.ViewModels;
using eShop.Festivals;

namespace eShop.ClientApp.Views;
internal static class FestivalPopup
{
    public static void Show(Element owner, MapViewModel model)
    {
        var display=model.FestivalDisplay;
        if(display?.Festival is not {} festival){System.Diagnostics.Debug.WriteLine("[Festival] No current festival.");return;}
        Element current=owner;while(current is not null&&current is not ContentPage)current=current.Parent;
        var page=current as ContentPage??Shell.Current?.CurrentPage as ContentPage;
        if(page?.Content is null){System.Diagnostics.Debug.WriteLine("[Festival] No page surface.");return;}
        if(page.Content is not Grid){var content=page.Content;page.Content=null;page.Content=new Grid{Children={content}};}
        var root=(Grid)page.Content;
        if(root.Children.OfType<Grid>().Any(x=>x.AutomationId=="MapFestivalPopup"))return;
        var overlay=new Grid{ZIndex=120,AutomationId="MapFestivalPopup",BackgroundColor=Color.FromArgb("#22000000")};
        var outside=new BoxView{Color=Colors.Transparent};var dismiss=new TapGestureRecognizer();dismiss.Tapped+=(_,_)=>root.Children.Remove(overlay);outside.GestureRecognizers.Add(dismiss);overlay.Add(outside);
        var close=new Button{Text="×",FontSize=18,WidthRequest=40,HeightRequest=40,MinimumHeightRequest=40,Padding=0,HorizontalOptions=LayoutOptions.End,TextColor=Color.FromArgb("#34513E"),BackgroundColor=Colors.Transparent,AutomationId="FestivalPopupClose"};SemanticProperties.SetDescription(close,"关闭节日卡片");close.Clicked+=(_,_)=>root.Children.Remove(overlay);
        var web=new WebView{HeightRequest=370,BackgroundColor=Colors.Transparent,Source=new HtmlWebViewSource{Html=FestivalPresentation.PreviewHtml(festival,display.Today),BaseUrl="https://festival.local/"}};
        web.Navigating+=async(_,args)=>{if(!args.Url.StartsWith("https://festival.local/map",StringComparison.Ordinal))return;args.Cancel=true;root.Children.Remove(overlay);model.SearchText=festival.SearchTerm;await model.SearchNearbyCommand.ExecuteAsync(null);};
        var card=new VerticalStackLayout{WidthRequest=330,MaximumWidthRequest=360,HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Start,Margin=new Thickness(10,12),BackgroundColor=Colors.White,Children={close,web}};
        overlay.Add(card);Grid.SetRowSpan(overlay,Math.Max(1,root.RowDefinitions.Count));Grid.SetColumnSpan(overlay,Math.Max(1,root.ColumnDefinitions.Count));root.Add(overlay);
        System.Diagnostics.Debug.WriteLine("[Festival] Popup attached.");
    }
}
