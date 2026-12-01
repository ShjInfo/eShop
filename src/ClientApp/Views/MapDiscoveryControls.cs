using System.ComponentModel;
namespace eShop.ClientApp.Views;

// Shared by Google and Amap: compact context, search, filters, status and help.
public sealed class MapDiscoveryControls:ContentView
{
    private readonly Dictionary<string,Button> _buttons=[];
    private readonly Border _help;
    private readonly Button _community=new(){FontSize=12,TextColor=Color.FromArgb("#34513E"),LineBreakMode=LineBreakMode.TailTruncation,BackgroundColor=Colors.Transparent,Padding=0,HeightRequest=20,MinimumHeightRequest=20,MinimumWidthRequest=0,AutomationId="MapCommunity"};
    private readonly Button _clock=new(){FontSize=11,TextColor=Color.FromArgb("#506359"),BackgroundColor=Colors.Transparent,Padding=0,HeightRequest=20,MinimumHeightRequest=20,MinimumWidthRequest=0,AutomationId="MapCalendar"};
    private readonly Button _weather=new(){FontSize=10,TextColor=Color.FromArgb("#506359"),BackgroundColor=Colors.Transparent,Padding=0,HeightRequest=20,MinimumHeightRequest=20,MinimumWidthRequest=0,IsVisible=false,AutomationId="MapWeather"};
    private readonly Button _festival=new(){FontSize=11,FontAttributes=FontAttributes.Bold,TextColor=Color.FromArgb("#506359"),HorizontalOptions=LayoutOptions.End,VerticalOptions=LayoutOptions.Center,BackgroundColor=Colors.Transparent,Padding=0,BorderWidth=0,HeightRequest=20,MinimumHeightRequest=20,MinimumWidthRequest=0,AutomationId="MapFestival"};
    private readonly Label _status=new(){FontSize=12,TextColor=Color.FromArgb("#34513E"),LineBreakMode=LineBreakMode.WordWrap};
    private readonly Button _retry;
    private readonly Label _seasonDecor=new(){FontSize=32,HorizontalOptions=LayoutOptions.End,VerticalOptions=LayoutOptions.Start,Margin=new Thickness(0,4,12,0),InputTransparent=true};
    private MapViewModel _model;
    private Microsoft.Maui.Dispatching.IDispatcherTimer _timer;
    public MapDiscoveryControls()
    {
        var root=new VerticalStackLayout{Spacing=6};
        var place=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=4};place.Add(_community);place.Add(_weather,1);
        var context=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto)],ColumnSpacing=8};context.Add(place);context.Add(_clock,1);context.Add(_festival,2);
        root.Add(new Border{Padding=new Thickness(10,4),StrokeThickness=0,BackgroundColor=Color.FromArgb("#EBFFFFFF"),Content=context});
        _clock.Clicked+=(_,_)=>{if(_model is not null)StreetMapPopups.ShowCalendar(this,_model);};SemanticProperties.SetDescription(_clock,"打开节日日历，可切换公历和农历");
        _community.Clicked+=(_,_)=>{if(_model is not null)StreetMapPopups.ShowCommunities(this,_model);};SemanticProperties.SetDescription(_community,"展开附近平台小区，点击可浏览该小区");
        _weather.Clicked+=(_,_)=>{if(_model is not null)StreetMapPopups.ShowWeather(this,_model);};SemanticProperties.SetDescription(_weather,"点击查看当前小区天气详情");
        _festival.Clicked+=(_,_)=>{var model=_model??BindingContext as MapViewModel;System.Diagnostics.Debug.WriteLine($"[Festival] Open requested; model={model is not null}.");if(model is not null)FestivalPopup.Show(this,model);};SemanticProperties.SetDescription(_festival,"点击查看节日卡片");
        var input=new Entry{ClassId="CatalogSearchEntry",Placeholder="找商品、店铺、分类或抽奖",FontSize=14,MaxLength=80,BackgroundColor=Colors.Transparent,ReturnType=ReturnType.Search,AutomationId="MapSearchInput"};
        input.SetBinding(Entry.TextProperty,nameof(MapViewModel.SearchText));
        var search=new ImageButton{Source="map_search.png",WidthRequest=40,HeightRequest=40,Padding=10,BackgroundColor=Colors.Transparent,AutomationId="MapSearchSubmit"};
        SemanticProperties.SetDescription(search,"搜索附近");
        async Task SubmitSearch(){await input.HideSoftInputAsync(CancellationToken.None);input.Unfocus();if(_model is not null)await _model.SearchNearbyCommand.ExecuteAsync(null);}
        search.Clicked+=async(_,_)=>await SubmitSearch();
        input.Completed+=async(_,_)=>await SubmitSearch();
        var searchRow=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};searchRow.Add(input);searchRow.Add(search,1);
        var searchBox=new Border{Padding=new Thickness(10,0,2,0),Margin=new Thickness(10,0,10,8),VerticalOptions=LayoutOptions.End,Stroke=Color.FromArgb("#C5D7CD"),StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=20},BackgroundColor=Color.FromArgb("#DFFFFFFF"),Content=searchRow};
        var banner=new Grid{HeightRequest=106,IsClippedToBounds=true};
        banner.Add(new Image{Source="street_discovery.png",Aspect=Aspect.AspectFill});
        banner.Add(new BoxView{Color=Color.FromArgb("#50FFFFFF"),InputTransparent=true});
        banner.Add(_seasonDecor);
        banner.Add(new Label{Text="看看身边有什么新鲜事",FontSize=17,FontAttributes=FontAttributes.Bold,TextColor=Color.FromArgb("#194C35"),Margin=new Thickness(12,10),VerticalOptions=LayoutOptions.Start,InputTransparent=true});
        banner.Add(searchBox);root.Add(new Border{StrokeThickness=0,StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=12},Content=banner});
        var toolbar=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=6};
        var tags=new HorizontalStackLayout{Spacing=6};
        foreach(var (key,title) in new[]{("new-shops","新店"),("daily","优惠"),("lottery","抽奖"),("special","特色")})
        {
            var button=new Button{Text=title,FontSize=12,Padding=new Thickness(10,0),HeightRequest=40,MinimumHeightRequest=40,MinimumWidthRequest=44,CornerRadius=20,BorderWidth=1,BorderColor=Color.FromArgb("#CCD9D0"),BackgroundColor=Colors.White,TextColor=Color.FromArgb("#34513E"),AutomationId="MapScene_"+key};
            button.Clicked+=async(_,_)=>{if(_model is not null)await _model.SetSceneCommand.ExecuteAsync(key);};tags.Add(button);_buttons[key]=button;
        }
        toolbar.Add(tags);
        var help=new ImageButton{Source="map_help.png",WidthRequest=40,HeightRequest=40,Padding=7,CornerRadius=20,BackgroundColor=Colors.White,AutomationId="MapHelp"};
        SemanticProperties.SetDescription(help,"图标与定位说明");toolbar.Add(help,1);root.Add(toolbar);
        var close=new Button{Text="×",WidthRequest=36,HeightRequest=36,MinimumHeightRequest=36,Padding=0,BackgroundColor=Colors.Transparent,TextColor=Color.FromArgb("#34513E")};SemanticProperties.SetDescription(close,"关闭地图帮助");
        var heading=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};heading.Add(new Label{Text="街图使用说明",FontSize=14,FontAttributes=FontAttributes.Bold,VerticalOptions=LayoutOptions.Center});heading.Add(close,1);
        var helpBody=new VerticalStackLayout{Spacing=6,Children={heading}};
        foreach(var (title,body) in new[]{("定位与小区","获取客户位置后，以最近的平台小区中心展示店铺。拖动地图可浏览其他区域，定位按钮可重新定位。"),("搜索与筛选","搜索商品、店名或分类，结果对应店铺。再次点击已选标签可取消筛选。"),("到店与营业","点击店名或图钉查看名片和特色商品；到店进入本店商汇。休息中仍可下单，营业后处理。")})
        {
            var content=new Label{Text=body,FontSize=12,IsVisible=false,LineBreakMode=LineBreakMode.WordWrap};var toggle=new Button{Text=title+" ▾",FontSize=12,Padding=0,HeightRequest=32,MinimumHeightRequest=32,HorizontalOptions=LayoutOptions.Start,BackgroundColor=Colors.Transparent,TextColor=Color.FromArgb("#34513E")};
            toggle.Clicked+=(_,_)=>{content.IsVisible=!content.IsVisible;toggle.Text=title+(content.IsVisible?" ▴":" ▾");};helpBody.Add(toggle);helpBody.Add(content);
        }
        _help=new Border{IsVisible=false,Padding=10,Stroke=Color.FromArgb("#CCD9D0"),StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=10},BackgroundColor=Colors.White,Content=new ScrollView{MaximumHeightRequest=220,Content=helpBody}};
        close.Clicked+=(_,_)=>_help.IsVisible=false;help.Clicked+=(_,_)=>_help.IsVisible=!_help.IsVisible;root.Add(_help);
        _retry=new Button{Text="重试",FontSize=12,Padding=new Thickness(8,0),HeightRequest=32,MinimumHeightRequest=32,BackgroundColor=Colors.Transparent,TextColor=Color.FromArgb("#14532D")};
        _retry.Clicked+=async(_,_)=>{if(_model is not null)await _model.RetryCommand.ExecuteAsync(null);};
        var status=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],BackgroundColor=Color.FromArgb("#F2FFFFFF"),Padding=new Thickness(8,2)};status.Add(_status);status.Add(_retry,1);root.Add(status);
        Content=root;Loaded+=(_,_)=>{Attach();_timer??=Dispatcher.CreateTimer();_timer.Interval=TimeSpan.FromSeconds(30);_timer.Tick-=Tick;_timer.Tick+=Tick;_timer.Start();};
        Unloaded+=(_,_)=>{_timer?.Stop();if(_model is not null)_model.PropertyChanged-=Changed;_model=null;_help.IsVisible=false;};
    }
    private void Tick(object sender,EventArgs e)=>_model?.RefreshClock();
    protected override void OnBindingContextChanged(){base.OnBindingContextChanged();Attach();}
    private void Attach(){if(_model is not null)_model.PropertyChanged-=Changed;_model=BindingContext as MapViewModel;if(_model is not null)_model.PropertyChanged+=Changed;Paint();}
    private void Changed(object sender,PropertyChangedEventArgs e){if(Dispatcher.IsDispatchRequired)Dispatcher.Dispatch(Paint);else Paint();}
    private void Paint()
    {
        _community.Text=_model?.CommunityName;_clock.Text=_model?.ClockText;_festival.Text=_model?.FestivalText;_status.Text=_model?.MapStatus;
        _weather.IsVisible=_model?.CommunityWeather?.Available==true;if(_model?.CommunityWeather is {Available:true} weather)_weather.Text=$"{StreetMapPopups.WeatherGlyph(weather.Icon)} {weather.Temperature}° · {weather.Text}";
        var festival=_model?.FestivalDisplay?.Festival;_seasonDecor.Text=festival?.ChangeStreetScene==true?eShop.Festivals.PlatformFestivalRules.Glyph(festival.Icon)+" ✦":"";
        _festival.FontAttributes=FontAttributes.Bold;_festival.TextColor=festival?.Theme switch{"festive-red"=>Color.FromArgb("#982B32"),"warm-gold"=>Color.FromArgb("#81511D"),"winter-blue"=>Color.FromArgb("#285B81"),_=>Color.FromArgb("#225C48")};
        if(_status.Parent is Grid panel)panel.IsVisible=!string.IsNullOrWhiteSpace(_status.Text);
        _retry.IsVisible=_model?.HasMapNotice==true&&!_model.IsLoading;
        foreach(var (key,button) in _buttons){var selected=_model?.Scene==key;button.BackgroundColor=selected?Color.FromArgb("#14532D"):Colors.White;button.TextColor=selected?Colors.White:Color.FromArgb("#34513E");SemanticProperties.SetHint(button,selected?"已选中，再次点击取消":"未选中");}
    }
}
