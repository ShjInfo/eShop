#nullable enable
using eShop.ClientApp.Services.Shops;
namespace eShop.ClientApp.ViewModels;

public partial class MapViewModel
{
    private bool _resolvingCommunity,_communityAttempted;
    private Task? _communityTask;
    private string _appliedSearch="";
    public bool HasSearchTerm=>_appliedSearch.Length>0;
    [ObservableProperty] private string _searchText="";
    [ObservableProperty] private string _communityName="定位平台小区中";
    public string ClockText { get { var now=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));return StreetMapDatePreference.Lunar?"农历 "+eShop.Festivals.StreetCalendarRules.LunarText(DateOnly.FromDateTime(now.DateTime),true)+now.ToString(" HH:mm"):"公历 "+now.ToString("MM-dd HH:mm"); } }
    public Guid? CurrentCommunityId { get; private set; }
    public eShop.Community.CommunityWeather? CommunityWeather { get; private set; }
    private DateTimeOffset _weatherReadAt;
    private bool _weatherLoading;
    internal async Task RefreshCommunityWeatherAsync()
    {
        if(_weatherLoading||_discovery is null||CurrentCommunityId is not {} id)return;
        _weatherLoading=true;var visibility=_visibilityVersion;var environment=_customers?.Current.Scope.Environment;
        try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));var weather=await _discovery.GetCommunityWeatherAsync(id,timeout.Token);if(_visible&&id==CurrentCommunityId&&visibility==_visibilityVersion&&environment==_customers?.Current.Scope.Environment){CommunityWeather=weather;_weatherReadAt=DateTimeOffset.UtcNow;OnPropertyChanged(nameof(CommunityWeather));}}
        catch(Exception e)when(e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException){}
        finally{_weatherLoading=false;if(CurrentCommunityId!=id&&_visible)_=RefreshCommunityWeatherAsync();}
    }
    private int _communityChoiceVersion;
    internal Task<eShop.Festivals.StreetCalendarMonth> GetStreetCalendarAsync(int year,int month,CancellationToken ct)
        =>_discovery?.GetStreetCalendarAsync(year,month,ct)??throw new InvalidOperationException("节日日历暂不可用。");
    internal Task<MapPlatformCommunity[]> GetAdjacentCommunitiesAsync(CancellationToken ct)
    {
        var center=_queryCenter??MapCenter??CurrentLocation;
        if(center is null||_discovery is null)throw new InvalidOperationException("请等待地图定位后重试。");
        return _discovery.GetAdjacentCommunitiesAsync(center.Latitude,center.Longitude,ct);
    }
    internal async Task SelectCommunityByIdAsync(Guid id)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var item=(await GetAdjacentCommunitiesAsync(timeout.Token)).FirstOrDefault(x=>x.Id==id);
        if(item is not null)await SelectCommunityAsync(item);
    }
    internal async Task SelectCommunityAsync(MapPlatformCommunity item)
    {
        if(!_visible||item.Id==Guid.Empty||!double.IsFinite(item.Latitude)||!double.IsFinite(item.Longitude)||Math.Abs(item.Latitude)>90||Math.Abs(item.Longitude)>180)return;
        _communityChoiceVersion++;_locationCts?.Cancel();_idleCts?.Cancel();_loadCts?.Cancel();_cache.Clear();SelectedShop=null;
        CurrentCommunityId=item.Id;CommunityName=item.Name;_communityAttempted=true;_resolvingCommunity=false;LocationNotice=null;
        CommunityWeather=null;OnPropertyChanged(nameof(CommunityWeather));_=RefreshCommunityWeatherAsync();
        _queryCenter=new Location(item.Latitude,item.Longitude);_selectedCameraCenter=_queryCenter;MapCenter=_queryCenter;
        OnPropertyChanged(nameof(CurrentCommunityId));OnPropertyChanged(nameof(MapStatus));
        await LoadNearbyAsync();
    }
    public eShop.Festivals.FestivalDisplay FestivalDisplay=>FestivalThemeState.Current;
    public string FestivalText=>FestivalDisplay is {Festival:{} festival,DaysLeft:{} days}
        ?$"{eShop.Festivals.PlatformFestivalRules.Glyph(festival.Icon)} {festival.Name} · "+(days==0?"今天":$"{days}天"):"节日待更新";
    public string MapStatus=>_resolvingCommunity?"正在确定最近的平台小区…":IsLoading?"正在加载店铺…":MapNotice??(SceneStatus.Length>0?SceneStatus:
        !Stores.Any()?(_appliedSearch.Length>0?"附近暂无匹配店铺，换个关键词试试。":"当前区域暂无平台店铺，可移动地图浏览。"):"");
    public string DirectoryCaption=>$"{(_appliedSearch.Length>0?"搜索结果":"附近店铺")} · {Stores.Count()}";
    private bool _festivalLoading;
    private DateTimeOffset _festivalReadAt;
    internal void RefreshClock(){OnPropertyChanged(nameof(ClockText));OnPropertyChanged(nameof(FestivalText));if(_visible&&!_festivalLoading&&DateTimeOffset.UtcNow-_festivalReadAt>TimeSpan.FromMinutes(1))_ = RefreshFestivalAsync();if(_visible&&DateTimeOffset.UtcNow-_weatherReadAt>TimeSpan.FromMinutes(5))_=RefreshCommunityWeatherAsync();}
    private async Task RefreshFestivalAsync()
    {
        if(_discovery is null||_festivalLoading)return;
        _festivalLoading=true;
        try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));await _discovery.GetPlatformFestivalAsync(timeout.Token);OnPropertyChanged(nameof(FestivalDisplay));OnPropertyChanged(nameof(FestivalText));}
        catch(Exception e)when(e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException){}
        finally{_festivalReadAt=DateTimeOffset.UtcNow;_festivalLoading=false;}
    }
    internal async Task ResolveRequestedNativeLocationAsync(Location location)
    {
        if(!_visible)return;
        _communityAttempted=false;
        UpdateNativeLocation(location,userRequested:true);
        await ResolveCommunityAsync(location);
        await LoadNearbyAsync();
    }
    [RelayCommand]
    private async Task SearchNearbyAsync()
    {
        var text=SearchText.Trim();
        if(text.Length>80){LocationNotice="搜索内容最多80字。";return;}
        _loadCts?.Cancel();_appliedSearch=text;_cache.Clear();SelectedShop=null;
        await QueryAsync(false,true);
    }
    private async Task ResolveCommunityAsync(Location location)
    {
        if(_communityTask is not null){await _communityTask;return;}
        if(_communityAttempted||_discovery is null)return;
        _communityAttempted=true;_resolvingCommunity=true;
        OnPropertyChanged(nameof(MapStatus));
        try{_communityTask=ResolveCommunityCoreAsync(location);await _communityTask;}
        finally{_communityTask=null;}
    }
    private async Task ResolveCommunityCoreAsync(Location location)
    {
        var visibility=_visibilityVersion;var environment=_customers?.Current.Scope.Environment;var choiceVersion=_communityChoiceVersion;
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var community=await _discovery!.GetNearestCommunityAsync(location.Latitude,location.Longitude,timeout.Token);
            if(!_visible||visibility!=_visibilityVersion||environment!=_customers?.Current.Scope.Environment||choiceVersion!=_communityChoiceVersion)return;
            if(community is null){CommunityName="平台小区未配置";LocationNotice="未找到有中心点的平台小区，按当前位置浏览。";return;}
            if(!double.IsFinite(community.Latitude)||!double.IsFinite(community.Longitude)||Math.Abs(community.Latitude)>90||Math.Abs(community.Longitude)>180)
                throw new InvalidOperationException("平台小区中心位置无效。");
            CurrentCommunityId=community.Id;OnPropertyChanged(nameof(CurrentCommunityId));CommunityName=community.Name;LocationNotice=null;
            CommunityWeather=null;OnPropertyChanged(nameof(CommunityWeather));_=RefreshCommunityWeatherAsync();
            _idleCts?.Cancel();
            _queryCenter=new Location(community.Latitude,community.Longitude);_selectedCameraCenter=_queryCenter;MapCenter=_queryCenter;
            await LoadNearbyAsync();
        }
        catch(Exception e)when(e is HttpRequestException or InvalidOperationException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if(_visible&&visibility==_visibilityVersion&&choiceVersion==_communityChoiceVersion){CommunityName="平台小区暂不可用";LocationNotice="小区定位暂不可用，可重试或移动地图浏览。";}
        }
        finally{_resolvingCommunity=false;OnPropertyChanged(nameof(MapStatus));}
    }
}
