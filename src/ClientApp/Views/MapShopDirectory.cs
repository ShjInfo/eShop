#nullable enable
using System.ComponentModel;
#if !ANDROID
using CommunityToolkit.Maui.Behaviors;
#endif
namespace eShop.ClientApp.Views;

// On phones the directory is a bottom drawer; names stay cheap until selected.
public sealed class MapShopDirectory:ContentView
{
    private readonly Button _toggle=new(){FontSize=13,Padding=new Thickness(8,0),HeightRequest=40,MinimumHeightRequest=40,BackgroundColor=Colors.Transparent,TextColor=Color.FromArgb("#34513E"),AutomationId="MapDirectoryToggle"};
    private readonly Button _close=new(){Text="×",WidthRequest=36,HeightRequest=36,MinimumHeightRequest=36,Padding=0,BackgroundColor=Colors.Transparent,TextColor=Color.FromArgb("#34513E"),AutomationId="MapDirectoryClose"};
    private readonly VerticalStackLayout _body=new(){Spacing=4};
    private MapViewModel? _model;
    private bool _expanded,_selected;
    public MapShopDirectory()
    {
        HorizontalOptions=LayoutOptions.Fill;VerticalOptions=LayoutOptions.End;MaximumWidthRequest=640;
        var heading=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};heading.Add(_toggle);heading.Add(_close,1);
        SemanticProperties.SetDescription(_close,"收起店铺面板和地图名片");
        _toggle.Clicked+=(_,_)=>{_expanded=!_expanded;Render();};
        _close.Clicked+=(_,_)=>{_expanded=false;_model?.ClearShopCommand.Execute(null);Render();};
        var layout=new VerticalStackLayout{Spacing=2,Children={heading,_body}};
        Content=new Border{Padding=new Thickness(10,2,10,6),Stroke=Color.FromArgb("#CDD9D2"),StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=14},BackgroundColor=Colors.White,Content=layout};
        if(DeviceInfo.Platform==DevicePlatform.WinUI)IsVisible=false;
    }
    protected override void OnBindingContextChanged(){if(_model is not null)_model.PropertyChanged-=Changed;base.OnBindingContextChanged();_model=BindingContext as MapViewModel;if(_model is not null)_model.PropertyChanged+=Changed;Render();}
    private void Changed(object? sender,PropertyChangedEventArgs e)
    {
        if(Dispatcher.IsDispatchRequired){Dispatcher.Dispatch(()=>Changed(sender,e));return;}
        if(e.PropertyName==nameof(MapViewModel.SelectedShop)){if(_model?.SelectedShop is not null)_expanded=true;else if(_selected)_expanded=false;_selected=_model?.SelectedShop is not null;}
        if(e.PropertyName is nameof(MapViewModel.NearbyShops) or nameof(MapViewModel.SelectedShop) or nameof(MapViewModel.Stores) or nameof(MapViewModel.IsLoading) or nameof(MapViewModel.HasMore))Render();
    }
    private void Render()
    {
        _body.Clear();if(_model is not {} model)return;
        _toggle.Text=(model.SelectedShop?.Name??model.DirectoryCaption)+(_expanded?" ▾":" ▴");_close.IsVisible=_expanded||model.HasSelectedShop;
        _body.IsVisible=_expanded;if(!_expanded)return;
        if(model.SelectedShop is not null){_body.Add(new MapShopPreview{ShowShopCard=false,BindingContext=model});return;}
        // A previous ScrollView can retain its native content after removal.
        // Each render owns a new list instead of reparenting that native view.
        var rows=new VerticalStackLayout{Spacing=4};
        var shops=model.NearbyShops.Where(shop=>model.Stores.Any(pin=>pin.ShopId==shop.Id));
        foreach(var group in shops.GroupBy(shop=>model.HasSearchTerm?"搜索结果":string.IsNullOrWhiteSpace(shop.CategoryName)?"其他店铺":shop.CategoryName))
        {
            rows.Add(new Label{Text=group.Key,FontSize=12,TextColor=Color.FromArgb("#697A70"),Margin=new Thickness(6,4)});
            foreach(var shop in group)
            {
                var name=new Button{Text=shop.Name,FontSize=14,HorizontalOptions=LayoutOptions.Fill,HeightRequest=40,MinimumHeightRequest=40,Padding=6,BackgroundColor=Colors.White,TextColor=Color.FromArgb("#34513E")};
                var details=new Button{Text="详情…",FontSize=12,HeightRequest=40,MinimumHeightRequest=40,Padding=6,BackgroundColor=Colors.White,TextColor=Color.FromArgb("#34513E")};
                var intro=new Label{IsVisible=false,FontSize=12,Padding=8,TextColor=Color.FromArgb("#34513E")};
                details.Clicked+=(_,_)=>model.SelectPin(shop.Id);
                async Task Show(){intro.IsVisible=true;intro.Text=await model.DirectoryIntroductionAsync(shop);}
                var pointer=new PointerGestureRecognizer();pointer.PointerEntered+=async(_,_)=>await Show();pointer.PointerExited+=(_,_)=>intro.IsVisible=false;name.GestureRecognizers.Add(pointer);
#if ANDROID
                name.Clicked += (_, _) => model.SelectPin(shop.Id);
                // The directory replaces its rows as selection changes. A native long click
                // stays with its button instead of registering a process-wide accessibility listener.
                async void ShowOnLongClick(object? sender, Android.Views.View.LongClickEventArgs args)
                {
                    args.Handled = true;
                    await Show();
                }

                name.HandlerChanged += (_, _) =>
                {
                    if (name.Handler?.PlatformView is Android.Views.View button)
                        button.LongClick += ShowOnLongClick;
                };
                name.HandlerChanging += (_, args) =>
                {
                    if (args.OldHandler?.PlatformView is Android.Views.View button)
                        button.LongClick -= ShowOnLongClick;
                };
#else
                var pressedUntil = DateTimeOffset.MinValue;
                name.Clicked+=(_,_)=>{if(DateTimeOffset.UtcNow>=pressedUntil)model.SelectPin(shop.Id);};
                name.Behaviors.Add(new TouchBehavior{LongPressDuration=550,LongPressCommand=new Command(async()=>{pressedUntil=DateTimeOffset.UtcNow.AddSeconds(1);await Show();})});
#endif
                var line=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};line.Add(name);line.Add(details,1);rows.Add(line);rows.Add(intro);
            }
        }
        if(!model.Stores.Any())rows.Add(new Label{Text=model.IsLoading?"正在加载…":"当前区域暂无匹配店铺",FontSize=12,Margin=8});
        _body.Add(new ScrollView{MaximumHeightRequest=160,Content=rows});
        if(model.HasMore){var more=new Button{Text="加载更多",FontSize=12,HeightRequest=36,MinimumHeightRequest=36,BackgroundColor=Colors.Transparent,TextColor=Color.FromArgb("#34513E"),Command=model.LoadMoreCommand};_body.Add(more);}
    }
}
