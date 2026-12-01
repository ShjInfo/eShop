#if WINDOWS
#nullable enable
// Desktop storefront layout; Shell navigation stays in CatalogView.Windows.cs.
using eShop.ClientApp.Models.Catalog;
using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

public partial class CatalogView
{
    private View? _originalCatalogContent;
    private Grid? _windowsShopContent,_windowsBrowser;
    private CollectionView? _windowsShopProducts;
    private Border? _windowsCategories;
    private Label? _windowsCategoryTitle,_windowsResultCount,_windowsShopNotice,_windowsCategoryCount;
    private Entry? _windowsSearch;
    private Button? _windowsCategoryToggle;
    private GridItemsLayout? _windowsProductLayout;
    private bool _windowsCategoryCollapsed;
    private int _windowsResizeRevision;
    private readonly Color _windowsInk=Color.FromArgb("#243E30");

    partial void ConfigureWindowsShopCatalog()
    {
        _originalCatalogContent=Content;
        SizeChanged+=(_,_)=>ResizeWindowsCatalog();
    }

    partial void RefreshWindowsShopCatalog(string? propertyName)
    {
        if(propertyName is not(null or nameof(CatalogViewModel.IsShopMode) or nameof(CatalogViewModel.SelectedType)
            or nameof(CatalogViewModel.TypeFilterTitle) or nameof(CatalogViewModel.Products) or nameof(CatalogViewModel.HasMoreItems)
            or nameof(CatalogViewModel.ShopStatus) or nameof(CatalogViewModel.FocusMessage)))return;
        if(Dispatcher.IsDispatchRequired){Dispatcher.Dispatch(()=>RefreshWindowsShopCatalog(propertyName));return;}
        if(_viewModel.IsShopMode)
        {
            _windowsShopContent??=CreateWindowsShopCatalog();
            if(!ReferenceEquals(Content,_windowsShopContent))Content=_windowsShopContent;
            _windowsCategoryTitle!.Text=_viewModel.SelectedType?.Type??"全部商品";
            _windowsResultCount!.Text=$"已显示 {_viewModel.Products.Count} 件"+(_viewModel.HasMoreItems?" · 向下浏览更多":"");
            _windowsCategoryCount!.Text=$"本店分类 · {_viewModel.Types.Count}";
            _windowsShopNotice!.Text=string.Join("  ",new[]{_viewModel.ShopStatus,_viewModel.FocusMessage}.Where(s=>!string.IsNullOrWhiteSpace(s)));
            _windowsShopNotice.IsVisible=!string.IsNullOrWhiteSpace(_windowsShopNotice.Text);
            ResizeWindowsCatalog();
        }
        else if(_originalCatalogContent is not null&&!ReferenceEquals(Content,_originalCatalogContent))Content=_originalCatalogContent;
    }

    private Grid CreateWindowsShopCatalog()
    {
        var root=new Grid{Padding=new Thickness(18,12,18,12),RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star)],RowSpacing=10,BackgroundColor=Colors.White,AutomationId="WindowsShopCatalog"};
        var searchRow=new Grid{ColumnDefinitions=[new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Auto)],ColumnSpacing=8};
        _windowsCategoryToggle=DesktopButton("☰",36);_windowsCategoryToggle.AutomationId="WindowsShopCategoryToggle";
        SemanticProperties.SetDescription(_windowsCategoryToggle,"展开或收起本店分类");
        _windowsCategoryToggle.Clicked+=(_,_)=>ToggleWindowsCategories();
        searchRow.Add(_windowsCategoryToggle);
        _windowsSearch=new Entry{ClassId="CatalogSearchEntry",Placeholder="按商品名称开头搜索",FontSize=14,BackgroundColor=Colors.Transparent,ReturnType=ReturnType.Search,MaxLength=120,AutomationId="WindowsShopSearch",TextColor=_windowsInk};
        _windowsSearch.SetBinding(Entry.TextProperty,nameof(CatalogViewModel.BarcodeText),BindingMode.TwoWay);
        _windowsSearch.Completed+=async(_,_)=>await SearchWindowsShopAsync();
        var find=new ImageButton{Source="map_search.png",WidthRequest=44,HeightRequest=44,Padding=12,BackgroundColor=Colors.Transparent,AutomationId="WindowsShopSearchSubmit"};
        SemanticProperties.SetDescription(find,"搜索本店商品");find.Clicked+=async(_,_)=>await SearchWindowsShopAsync();
        var searchBox=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],HeightRequest=44};searchBox.Add(_windowsSearch);searchBox.Add(find,1);
        searchRow.Add(new Border{Stroke=Color.FromArgb("#B9C9C0"),StrokeShape=new RoundRectangle{CornerRadius=9},Padding=new Thickness(12,0,0,0),Content=searchBox},1);
        var about=DesktopButton("本店介绍");about.Clicked+=async(_,_)=>await DisplayAlertAsync("本店介绍",string.Join("\n\n",new[]{_viewModel.ShopIntroduction,_viewModel.ShopAnnouncement}.Where(s=>!string.IsNullOrWhiteSpace(s))) is {Length:>0} text?text:"本店暂未填写介绍。","关闭");
        var support=DesktopButton("客服");support.Clicked+=OpenShopSupport;
        var message=DesktopButton("留言");message.Clicked+=OpenShopMessage;
        searchRow.Add(about,2);searchRow.Add(support,3);searchRow.Add(message,4);root.Add(searchRow);
        _windowsShopNotice=new Label{FontSize=12,TextColor=Color.FromArgb("#65756C"),LineBreakMode=LineBreakMode.WordWrap,AutomationId="WindowsShopStatus"};root.Add(_windowsShopNotice,0,1);
        _windowsBrowser=new Grid{ColumnDefinitions=[new(new GridLength(236)),new(GridLength.Star)],ColumnSpacing=18};root.Add(_windowsBrowser,0,2);
        var categoryContent=new Grid{Padding=10,RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)],RowSpacing=6};
        var categoryHeading=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};categoryHeading.Add(new Label{Text="分类导航",FontSize=14,TextColor=_windowsInk,VerticalOptions=LayoutOptions.Center});
        var collapse=DesktopButton("‹",30);collapse.Clicked+=(_,_)=>ToggleWindowsCategories();SemanticProperties.SetDescription(collapse,"收起本店分类");categoryHeading.Add(collapse,1);categoryContent.Add(categoryHeading);
        _windowsCategoryCount=new Label{FontSize=12,TextColor=Color.FromArgb("#697A70")};categoryContent.Add(_windowsCategoryCount,0,1);
        var all=DesktopButton("全部商品");all.AutomationId="WindowsShopAllProducts";all.HorizontalOptions=LayoutOptions.Fill;
        all.Clicked+=async(_,_)=>
        {
            if(_viewModel.IsBusy)return;
            foreach(var type in _viewModel.Types)_viewModel.SetTypeSelection(type,false);
            _viewModel.SelectCatalogBrand(null);
            _viewModel.BarcodeText="";
            await _viewModel.ClearFilterCommand.ExecuteAsync(null);
        };categoryContent.Add(all,0,2);
        var categories=new CollectionView{SelectionMode=SelectionMode.None,VerticalScrollBarVisibility=ScrollBarVisibility.Default,AutomationId="WindowsShopCategories",ItemSizingStrategy=ItemSizingStrategy.MeasureAllItems};
        categories.SetBinding(ItemsView.ItemsSourceProperty,nameof(CatalogViewModel.Types));
        categories.ItemTemplate=new DataTemplate(()=>
        {
            var row=DesktopButton("");row.Margin=new Thickness(0,2);row.HorizontalOptions=LayoutOptions.Fill;row.SetBinding(Button.TextProperty,"Value.Type");row.SetBinding(ToolTipProperties.TextProperty,"Value.Type");
            row.HandlerChanged+=(_,_)=>{if(row.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Button native)native.HorizontalContentAlignment=Microsoft.UI.Xaml.HorizontalAlignment.Left;};
            var selected=new DataTrigger(typeof(Button)){Binding=new Binding("Selected"),Value=true};selected.Setters.Add(new Setter{Property=BackgroundColorProperty,Value=Color.FromArgb("#E5F1E9")});row.Triggers.Add(selected);
            row.Clicked+=async(sender,_)=>
            {
                if(sender is not Button{BindingContext:CatalogTypeSelectionViewModel type}||_viewModel.IsBusy)return;
                _viewModel.BarcodeText="";_viewModel.SelectCatalogBrand(null);_viewModel.SetTypeSelection(type,true);await _viewModel.ApplyFilterCommand.ExecuteAsync(null);
            };return row;
        });
        categoryContent.Add(categories,0,3);
        _windowsCategories=new Border{Stroke=Color.FromArgb("#E5E9E7"),StrokeShape=new RoundRectangle{CornerRadius=12},BackgroundColor=Color.FromArgb("#F7F8F7"),Content=categoryContent};_windowsBrowser.Add(_windowsCategories);
        var results=new Grid{RowDefinitions=[new(GridLength.Auto),new(GridLength.Star)],RowSpacing=7};_windowsBrowser.Add(results,1);
        var resultHeading=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
        _windowsCategoryTitle=new Label{FontSize=14,TextColor=_windowsInk};_windowsResultCount=new Label{FontSize=12,TextColor=Color.FromArgb("#697A70"),VerticalOptions=LayoutOptions.Center};resultHeading.Add(_windowsCategoryTitle);resultHeading.Add(_windowsResultCount,1);results.Add(resultHeading);
        _windowsProductLayout=new GridItemsLayout(3,ItemsLayoutOrientation.Vertical){HorizontalItemSpacing=8,VerticalItemSpacing=10};
        _windowsShopProducts=new CollectionView{ItemsLayout=_windowsProductLayout,ItemSizingStrategy=ItemSizingStrategy.MeasureAllItems,SelectionMode=SelectionMode.None,VerticalScrollBarVisibility=ScrollBarVisibility.Always,RemainingItemsThreshold=4,RemainingItemsThresholdReachedCommand=_viewModel.LoadMoreCommand,AutomationId="WindowsShopProducts"};
        _windowsShopProducts.SetBinding(ItemsView.ItemsSourceProperty,nameof(CatalogViewModel.Products));
        var empty=new Label{FontSize=14,TextColor=Color.FromArgb("#697A70"),HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Center};empty.SetBinding(Label.TextProperty,nameof(CatalogViewModel.EmptyCatalogText));_windowsShopProducts.EmptyView=empty;
        _windowsShopProducts.ItemTemplate=new DataTemplate(()=>
        {
            var product=new Templates.ProductTemplate{OpenDetailsCommand=_viewModel.PreviewCatalogItemCommand,AddToCartCommand=_viewModel.AddCatalogToCartCommand,Margin=0};
            var card=new Border{StrokeThickness=2,Stroke=Colors.Transparent,StrokeShape=new RoundRectangle{CornerRadius=12},Content=product};
            var focused=new DataTrigger(typeof(Border)){Binding=new Binding(nameof(CatalogItem.IsRouteFocused)),Value=true};focused.Setters.Add(new Setter{Property=Border.StrokeProperty,Value=new SolidColorBrush(Color.FromArgb("#176549"))});focused.Setters.Add(new Setter{Property=BackgroundColorProperty,Value=Color.FromArgb("#E4F5EB")});card.Triggers.Add(focused);return card;
        });
        var productArea=new Grid();productArea.Add(_windowsShopProducts);var busy=new ActivityIndicator{Color=Color.FromArgb("#14532D"),HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Center};busy.SetBinding(ActivityIndicator.IsRunningProperty,nameof(CatalogViewModel.IsBusy));busy.SetBinding(IsVisibleProperty,nameof(CatalogViewModel.IsBusy));productArea.Add(busy);results.Add(productArea,0,1);
        productArea.SizeChanged+=(_,_)=>
        {
            var revision=++_windowsResizeRevision;
            // WinUI must finish measuring the current items before changing
            // their column count, especially when the category pane collapses.
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(100),()=>
            {
                if(revision!=_windowsResizeRevision||productArea.Width<=0)return;
                var span=Math.Clamp((int)(productArea.Width/245),1,5);
                if(_windowsProductLayout.Span!=span)_windowsProductLayout.Span=span;
            });
        };
        return root;
    }

    private Button DesktopButton(string text,double? width=null)=>new(){Text=text,FontSize=13,HeightRequest=40,MinimumHeightRequest=36,Padding=new Thickness(10,0),BackgroundColor=Colors.Transparent,TextColor=_windowsInk,WidthRequest=width??-1};
    private void ToggleWindowsCategories(){_windowsCategoryCollapsed=!_windowsCategoryCollapsed;ResizeWindowsCatalog();}
    private async Task SearchWindowsShopAsync(){_viewModel.SelectedSearchField="商品";_windowsSearch?.Unfocus();await _viewModel.SearchCommand.ExecuteAsync(null);}
    private void ResizeWindowsCatalog()
    {
        if(_windowsBrowser is null||_windowsCategories is null)return;
        _windowsCategories.IsVisible=!_windowsCategoryCollapsed;
        _windowsBrowser.ColumnDefinitions[0].Width=_windowsCategoryCollapsed?0:Width>=1100?236:196;
        _windowsBrowser.ColumnSpacing=_windowsCategoryCollapsed?0:18;
        _windowsCategoryToggle!.Text=_windowsCategoryCollapsed?"☰":"‹";
    }
}
#endif
