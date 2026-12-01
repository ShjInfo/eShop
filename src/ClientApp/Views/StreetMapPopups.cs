using eShop.ClientApp.Services.Shops;
using eShop.Festivals;

namespace eShop.ClientApp.Views;

internal static class StreetMapPopups
{
    internal static string WeatherGlyph(string code)=>code is "100" or "150"?"☀":code.StartsWith('3')?"☂":code.StartsWith('4')?"❄":code.StartsWith('5')?"≋":"☁";
    internal static void ShowWeather(Element owner,MapViewModel model)
    {
        if(model.CommunityWeather is not {Available:true} weather)return;
        var surface=Open(owner,"小区天气");if(surface is null)return;
        foreach(var text in new[]{model.CommunityName,$"{weather.Text} · {weather.Temperature}℃",$"体感 {weather.FeelsLike}℃ · {weather.Wind} · 湿度 {weather.Humidity}%",$"观测时间：{weather.ObservedAt?.ToOffset(TimeSpan.FromHours(8)):MM-dd HH:mm}"+(weather.Cached?"（缓存）":"")})surface.Body.Add(new Label{Text=text,FontSize=12,TextColor=Ink});
        foreach(var source in weather.Attribution??["和风天气"])surface.Body.Add(new Label{Text=source=="和风天气"?"天气数据：和风天气":source,FontSize=11,TextColor=Color.FromArgb("#687C6E")});
    }
    private static readonly Color Ink=Color.FromArgb("#34513E"), Selected=Color.FromArgb("#E9F3EC");
    private static Button Command(string text,string description,EventHandler action)
    {
        var button=new Button{Text=text,FontSize=12,Padding=new Thickness(8,2),MinimumHeightRequest=36,HeightRequest=36,MinimumWidthRequest=0,BackgroundColor=Colors.White,TextColor=Ink,BorderWidth=1,BorderColor=Color.FromArgb("#D6E2DA"),CornerRadius=7};
        SemanticProperties.SetDescription(button,description);button.Clicked+=action;return button;
    }
    private sealed record Surface(VerticalStackLayout Body,Action Close,CancellationToken Token);
    private static Surface Open(Element owner,string title)
    {
        Element current=owner;while(current is not null&&current is not ContentPage)current=current.Parent;
        var page=current as ContentPage??Shell.Current?.CurrentPage as ContentPage;
        if(page?.Content is null)return null;
        if(page.Content is not Grid){var content=page.Content;page.Content=null;page.Content=new Grid{Children={content}};}
        var root=(Grid)page.Content;
        if(root.Children.OfType<Grid>().Any(x=>x.AutomationId=="StreetMapPopover"))return null;
        var cancellation=new CancellationTokenSource();var overlay=new Grid{ZIndex=140,AutomationId="StreetMapPopover",BackgroundColor=Color.FromArgb("#22163B25")};
        void Close(){if(!root.Children.Contains(overlay))return;root.Children.Remove(overlay);cancellation.Cancel();page.Disappearing-=Disappear;}
        void Disappear(object sender,EventArgs args)=>Close();page.Disappearing+=Disappear;
        var outside=new BoxView{Color=Colors.Transparent};var dismiss=new TapGestureRecognizer();dismiss.Tapped+=(_,_)=>Close();outside.GestureRecognizers.Add(dismiss);overlay.Add(outside);
        var body=new VerticalStackLayout{Spacing=8};
        var heading=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};heading.Add(new Label{Text=title,FontSize=14,FontAttributes=FontAttributes.Bold,TextColor=Ink,VerticalOptions=LayoutOptions.Center});heading.Add(Command("×","关闭"+title,(_,_)=>Close()),1);body.Add(heading);
        var card=new Border{WidthRequest=Math.Min(350,Math.Max(260,page.Width-20)),MaximumWidthRequest=Math.Max(260,page.Width-20),HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Start,Margin=new Thickness(8,10),Padding=12,Stroke=Color.FromArgb("#C8D9CE"),StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=14},BackgroundColor=Colors.White,Content=new ScrollView{MaximumHeightRequest=Math.Max(180,page.Height-70),Content=body}};
        overlay.Add(card);Grid.SetRowSpan(overlay,Math.Max(1,root.RowDefinitions.Count));Grid.SetColumnSpan(overlay,Math.Max(1,root.ColumnDefinitions.Count));root.Add(overlay);
        return new(body,Close,cancellation.Token);
    }
    internal static void ShowCalendar(Element owner,MapViewModel model)
    {
        var surface=Open(owner,"节日日历");if(surface is null)return;
        var now=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));var today=DateOnly.FromDateTime(now.DateTime);var year=today.Year;var month=today.Month;var selected=today;var version=0;var almanacExpanded=false;
        var almanac=new VerticalStackLayout{Spacing=5};surface.Body.Add(almanac);
        var modes=new HorizontalStackLayout{Spacing=6};Button solar=null,lunar=null;
        void PaintMode(){solar.BackgroundColor=StreetMapDatePreference.Lunar?Colors.White:Selected;lunar.BackgroundColor=StreetMapDatePreference.Lunar?Selected:Colors.White;model.RefreshClock();}
        solar=Command("公历","顶部显示公历",(_,_)=>{StreetMapDatePreference.Lunar=false;PaintMode();});lunar=Command("农历","顶部显示农历",(_,_)=>{StreetMapDatePreference.Lunar=true;PaintMode();});modes.Add(solar);modes.Add(lunar);surface.Body.Add(modes);PaintMode();
        var title=new Label{FontSize=14,TextColor=Ink,HorizontalTextAlignment=TextAlignment.Center,VerticalOptions=LayoutOptions.Center};
        Button previous=null,next=null,back=null,retry=null;Label status=null;Grid grid=null;VerticalStackLayout details=null;
        var toolbar=new Grid{ColumnDefinitions=[new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto)],ColumnSpacing=5};
        previous=Command("‹","上个月",async(_,_)=>await Move(-1));next=Command("›","下个月",async(_,_)=>await Move(1));back=Command("今天","回到今天",async(_,_)=>{var d=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));today=DateOnly.FromDateTime(d.DateTime);year=today.Year;month=today.Month;selected=today;await Load();});toolbar.Add(previous);toolbar.Add(title,1);toolbar.Add(next,2);toolbar.Add(back,3);surface.Body.Add(toolbar);
        status=new Label{FontSize=12,TextColor=Ink};surface.Body.Add(status);
        grid=new Grid{ColumnSpacing=2,RowSpacing=2,ColumnDefinitions=[new(GridLength.Star),new(GridLength.Star),new(GridLength.Star),new(GridLength.Star),new(GridLength.Star),new(GridLength.Star),new(GridLength.Star)]};surface.Body.Add(grid);
        details=new VerticalStackLayout{Spacing=4};surface.Body.Add(details);surface.Body.Add(new Label{Text="节日以平台已发布日历为准 · 北京时间",FontSize=11,TextColor=Color.FromArgb("#687C6E")});
        retry=Command("重试","重新读取节日日历",async(_,_)=>await Load());retry.IsVisible=false;surface.Body.Add(retry);
        void Detail(StreetCalendarDay day){selected=day.Date;details.Clear();details.Add(new Label{Text=$"{day.Date:yyyy-MM-dd} · 农历{day.LunarFull}",FontSize=12,FontAttributes=FontAttributes.Bold,TextColor=Ink});if(day.Festivals.Length==0)details.Add(new Label{Text="当天暂无平台已发布节日。",FontSize=12,TextColor=Ink});foreach(var f in day.Festivals){details.Add(new Label{Text=f.Name+(f.LunarText.Length>0?" · "+f.LunarText:""),FontSize=12,FontAttributes=FontAttributes.Bold,TextColor=Ink});details.Add(new Label{Text=f.Description,FontSize=12,TextColor=Ink});}
            almanac.Clear();if(day.Almanac is {} a){var content=new VerticalStackLayout{Spacing=5,IsVisible=almanacExpanded};var caption=$"{a.YearGanZhi}年 · {a.MonthGanZhi}月 · {a.DayGanZhi}日 · 生肖{a.Zodiac}";Button toggle=null;toggle=Command(caption+(almanacExpanded?"　⌃":"　⌄"),$"展开或收起{day.Date:yyyy-MM-dd}黄历："+caption,(_,_)=>{almanacExpanded=!almanacExpanded;content.IsVisible=almanacExpanded;toggle.Text=caption+(almanacExpanded?"　⌃":"　⌄");});toggle.AutomationId="StreetAlmanacSummary";almanac.Add(toggle);
                void Line(string text,Color color=null,int size=12)=>content.Add(new Label{Text=text,TextColor=color??Ink,FontSize=size});
                Line($"{day.Date:yyyy-MM-dd} · 农历{day.LunarFull}");if(a.SolarTerm.Length>0)Line("节气："+a.SolarTerm);Line("宜："+string.Join("、",a.Yi),Color.FromArgb("#2C6844"));Line("忌："+string.Join("、",a.Ji),Color.FromArgb("#92523D"));Line(a.ChongSha+" · 值神："+a.DaySpirit);Line("传统民俗参考，各地历书可能有差异。",Color.FromArgb("#687C6E"),11);Line("历法资料："+a.Source,Color.FromArgb("#687C6E"),11);almanac.Add(content);}}
        void Paint(StreetCalendarMonth value){grid.Clear();grid.RowDefinitions.Clear();for(var row=0;row<7;row++)grid.RowDefinitions.Add(new(GridLength.Auto));for(var col=0;col<7;col++)grid.Add(new Label{Text=new[]{"日","一","二","三","四","五","六"}[col],FontSize=11,HorizontalTextAlignment=TextAlignment.Center,TextColor=Ink},col,0);
            for(var i=0;i<value.Days.Length;i++){var day=value.Days[i];var caption=day.Festivals.FirstOrDefault()?.Name??day.Lunar;var b=Command($"{day.Date.Day}\n{caption}", $"{day.Date:yyyy-MM-dd}，农历{day.LunarFull}，{string.Join("、",day.Festivals.Select(x=>x.Name))}",(_,_)=>{Detail(day);foreach(var item in grid.Children.OfType<Button>())item.BackgroundColor=Colors.White;});b.HeightRequest=44;b.MinimumHeightRequest=44;b.Padding=0;b.FontSize=11;b.BorderWidth=day.Date==today?1:0;b.TextColor=day.Festivals.Length>0?Color.FromArgb("#AB5638"):day.InMonth?Ink:Colors.Gray;if(day.Date==selected)b.BackgroundColor=Selected;b.Clicked+=(_,_)=>b.BackgroundColor=Selected;grid.Add(b,i%7,i/7+1);}
            Detail(value.Days.FirstOrDefault(x=>x.Date==selected)??value.Days.First(x=>x.InMonth));}
        async Task Move(int step){var d=new DateOnly(year,month,1).AddMonths(step);if(d.Year is < StreetCalendarRules.MinYear or > StreetCalendarRules.MaxYear)return;year=d.Year;month=d.Month;selected=new(year,month,1);await Load();}
        async Task Load(){var request=++version;title.Text=$"{year}年{month}月";previous.IsEnabled=year>2020||month>1;next.IsEnabled=year<2100||month<12;status.Text="正在读取节日日历…";retry.IsVisible=false;grid.Clear();details.Clear();almanac.Clear();try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(surface.Token);timeout.CancelAfter(TimeSpan.FromSeconds(10));var value=await model.GetStreetCalendarAsync(year,month,timeout.Token);if(request!=version||surface.Token.IsCancellationRequested)return;status.Text="";Paint(value);}catch(Exception e)when(e is HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException){if(request==version&&!surface.Token.IsCancellationRequested){status.Text="节日日历暂不可用，请重试。";retry.IsVisible=true;}}}
        _=Load();
    }
    internal static void ShowCommunities(Element owner,MapViewModel model)
    {
        var surface=Open(owner,"附近平台小区");if(surface is null)return;
        surface.Body.Add(new Label{Text="按距当前地图中心的距离排列，最多20个。",FontSize=11,TextColor=Ink});var status=new Label{FontSize=12,TextColor=Ink};surface.Body.Add(status);var list=new VerticalStackLayout{Spacing=7};surface.Body.Add(list);
        Button retry=null;retry=Command("重试","重新读取附近平台小区",async(_,_)=>await Load());retry.IsVisible=false;surface.Body.Add(retry);
        async Task Load(){list.Clear();status.Text="正在读取附近平台小区…";retry.IsVisible=false;try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(surface.Token);timeout.CancelAfter(TimeSpan.FromSeconds(10));var items=await model.GetAdjacentCommunitiesAsync(timeout.Token);if(surface.Token.IsCancellationRequested)return;status.Text=items.Length==0?"暂无已配置中心点的有效平台小区。":"";foreach(var item in items){var distance=item.DistanceMeters>=1000?$"{item.DistanceMeters/1000d:F1}公里":$"{item.DistanceMeters}米";var b=Command(item.Name+"　"+distance,"浏览平台小区"+item.Name,async(_,_)=>{if(surface.Token.IsCancellationRequested)return;surface.Close();await model.SelectCommunityAsync(item);});b.HeightRequest=44;b.MinimumHeightRequest=44;if(model.CurrentCommunityId==item.Id)b.BackgroundColor=Selected;list.Add(b);}}catch(Exception e)when(e is HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException){if(!surface.Token.IsCancellationRequested){status.Text="附近平台小区暂不可用，请等待地图加载后重试。";retry.IsVisible=true;}}}
        _=Load();
    }
}
