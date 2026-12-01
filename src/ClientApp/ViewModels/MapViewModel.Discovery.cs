#nullable enable
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class MapViewModel
{
    private readonly IMapDiscoveryService? _discovery;
    private readonly Dictionary<int,MapShopDiscovery> _sceneFacts=[];
    private CancellationTokenSource? _sceneCts;
    private int _sceneVersion;
    private string _scene="all";
    public string Scene=>_scene;
    [ObservableProperty] private string _sceneStatus="";

    private void InvalidateSceneData()
    {
        _sceneVersion++;_sceneCts?.Cancel();_sceneFacts.Clear();SceneStatus="";
    }
    [RelayCommand(AllowConcurrentExecutions=true)]
    private async Task SetSceneAsync(string kind)
    {
        if(!_visible||kind is not("new-shops" or "daily" or "lottery" or "special"))return;
        _scene=_scene==kind?"all":kind;OnPropertyChanged(nameof(Scene));
        await RefreshSceneAsync();
    }
    private async Task RefreshSceneAsync()
    {
        _sceneCts?.Cancel();var version=++_sceneVersion;
        SceneStatus="";
        if(Scene is "all" or "new-shops"){ApplyScene();return;}
        if(_discovery is null){SceneStatus="店铺活动服务未配置，可再次点击取消筛选。";ApplyScene();return;}
        using var cts=new CancellationTokenSource();_sceneCts=cts;
        var account=_customers?.Current.Scope;
        var shops=NearbyShops.ToArray();var failed=false;
        SceneStatus="正在查找附近店铺的活动…";
        try{
            using var gate=new SemaphoreSlim(3);
            var results=await Task.WhenAll(shops.Where(s=>!_sceneFacts.ContainsKey(s.Id)).Select(async shop=>{
                await gate.WaitAsync(cts.Token);
                try{return (shop.Id,Data:await _discovery.GetMapDiscoveryAsync(shop.Id,cts.Token));}
                catch(Exception e)when(e is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException||e is OperationCanceledException&&!cts.IsCancellationRequested){return (shop.Id,Data:(MapShopDiscovery?)null);}
                finally{gate.Release();}
            }));
            if(cts.IsCancellationRequested||!_visible||version!=_sceneVersion||account!=_customers?.Current.Scope)return;
            foreach(var result in results){if(result.Data is {} data)_sceneFacts[result.Id]=data;else failed=true;}
            ApplyScene();
            SceneStatus=failed?"部分店铺活动暂不可用，可取消筛选或稍后重试。":Stores.Any()?"":"当前已加载店铺中暂无此类内容，可加载更多或移动地图。";
        }catch(OperationCanceledException)when(cts.IsCancellationRequested){}
        finally{if(ReferenceEquals(_sceneCts,cts))_sceneCts=null;}
    }
    private void ApplyScene()
    {
        var now=DateTime.UtcNow;
        Stores=NearbyShops.Where(shop=>Scene switch{
            "new-shops"=>shop.OpenedOnUtc is {} opened&&opened<=now&&opened>=now.AddDays(-30),
            "daily"=>_sceneFacts.GetValueOrDefault(shop.Id)?.Items?.Any(p=>p.DailyDeal)==true,
            "lottery"=>_sceneFacts.GetValueOrDefault(shop.Id)?.Items?.Any(p=>p.Lottery)==true,
            "special"=>_sceneFacts.GetValueOrDefault(shop.Id)?.Items?.Any(p=>p.NewOrSpecial)==true,
            _=>true
        }).Select(ToStore).ToArray();
        if(SelectedShop is {} selected&&!Stores.Any(s=>s.ShopId==selected.Id))SelectedShop=null;
        if(Scene=="new-shops"&&!Stores.Any())SceneStatus="当前已加载店铺中暂无近30天开业的新店，可加载更多或移动地图。";
    }
}
