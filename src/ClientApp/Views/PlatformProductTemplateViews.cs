using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

public sealed class PlatformProductListView(IAppEnvironmentService environment):PlatformProductTemplateView(environment,false);
public sealed class PlatformProductCategoryView(IAppEnvironmentService environment):PlatformProductTemplateView(environment,true);
public sealed class PlatformProductTagView(IAppEnvironmentService environment,IProductTagService tags):PlatformProductTemplateView(environment,false,tags);
public sealed class PlatformProductBrandView(IAppEnvironmentService environment):PlatformProductTemplateView(environment,false,brands:true);

/// <summary>Administrative read-only views of the existing platform product catalog.</summary>
public class PlatformProductTemplateView:ContentPageBase
{
    private readonly IAppEnvironmentService _environment;
    private readonly bool _categories;
    private readonly bool _brands;
    private readonly IProductTagService _tags;
    private readonly SearchBar _search=new(){Placeholder="搜索商品名称"};
    private readonly Button _refresh=new(){Text="刷新"};
    private readonly Button _previous=new(){Text="上一页"};
    private readonly Button _next=new(){Text="下一页"};
    private readonly Label _summary=new(){VerticalTextAlignment=TextAlignment.Center};
    private readonly Label _message=new(){LineBreakMode=LineBreakMode.WordWrap};
    private readonly ActivityIndicator _busy=new(){IsVisible=false};
    private readonly CollectionView _rows=new(){SelectionMode=SelectionMode.None};
    private int _page;
    private int _count;
    private int _loadVersion;
    private const int PageSize=50;
    public PlatformProductTemplateView(IAppEnvironmentService environment,bool categories,IProductTagService tags=null,bool brands=false)
    {
        _environment=environment;_categories=categories;_tags=tags;_brands=brands;Title=brands?"商品品牌":tags is not null?"商品标签":categories?"商品分类":"商品列表";
        if(categories)_search.Placeholder="搜索商品分类名称或编号";
        if(tags is not null)_search.Placeholder="搜索商品标签名称或编号";
        if(brands)_search.Placeholder="搜索商品品牌名称或编号";
        _rows.EmptyView=new Label{Text=brands?"暂无匹配的商品品牌。":tags is not null?"暂无匹配的商品标签。":categories?"暂无匹配的商品分类。":"暂无匹配的商品。",Padding=12};
        _rows.ItemTemplate=new DataTemplate(()=>CreateRow(categories,tags is not null,brands));
        _refresh.Clicked+=async(_,_)=>await LoadAsync(0);
        _search.SearchButtonPressed+=async(_,_)=>await LoadAsync(0);
        _previous.Clicked+=async(_,_)=>await LoadAsync(_page-1);
        _next.Clicked+=async(_,_)=>await LoadAsync(_page+1);
        var toolbar=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=8};
        toolbar.Add(_search);toolbar.Add(_refresh,1);
        var status=new VerticalStackLayout{Spacing=4,Children={_message,_busy}};
        var footer=new Grid{ColumnDefinitions=[new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=12};
        footer.Add(_previous);footer.Add(_summary,1);footer.Add(_next,2);
        var grid=new Grid{Padding=16,RowSpacing=12,RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)]};
        grid.Add(toolbar);grid.Add(status,0,1);grid.Add(_rows,0,2);grid.Add(footer,0,3);Content=grid;
        AdminNavigationHost.WrapChild(this,brands?"template-brands":tags is not null?"template-tags":categories?"template-categories":"template-products");
    }
    private static View CreateRow(bool categories,bool tags,bool brands)
    {
        var name=new Label{FontAttributes=FontAttributes.Bold,FontSize=14,LineBreakMode=LineBreakMode.WordWrap};
        name.SetBinding(Label.TextProperty,brands?nameof(CatalogBrand.Brand):categories?nameof(CatalogType.Type):nameof(CatalogItem.Name));
        var id=new Label{FontSize=12};id.SetBinding(Label.TextProperty,new Binding("Id",stringFormat:"编号：{0}"));
        var layout=new VerticalStackLayout{Spacing=6,Children={name,id}};
        if(categories)
        {
            var order=new Label{FontSize=12};order.SetBinding(Label.TextProperty,new Binding(nameof(CatalogType.DisplayOrder),stringFormat:"排序：{0}"));layout.Add(order);
        }
        else if(!tags&&!brands)
        {
            var price=new Label();price.SetBinding(Label.TextProperty,new eShop.ClientApp.Services.Theme.MoneyExtension{Path=nameof(CatalogItem.Price),Prefix="价格："}.ProvideValue(null));
            var stock=new Label{FontSize=12};stock.SetBinding(Label.TextProperty,new Binding(nameof(CatalogItem.AvailableStock),stringFormat:"库存：{0}"));
            var type=new Label{FontSize=12};type.SetBinding(Label.TextProperty,new Binding("CatalogType.Type",stringFormat:"分类：{0}"));
            layout.Add(price);layout.Add(stock);layout.Add(type);
        }
        return new Border{Padding=12,Margin=new Thickness(0,0,0,6),Stroke=Colors.LightGray,Content=layout};
    }
    protected override async void OnAppearing(){base.OnAppearing();await LoadAsync(0);}
    protected override void OnDisappearing(){_loadVersion++;base.OnDisappearing();}
    private async Task LoadAsync(int page)
    {
        var version=++_loadVersion;SetBusy(true);_message.Text="";
        try
        {
            if(_brands)
            {
                var brands=await _environment.CatalogService.GetCatalogBrandAsync();if(version!=_loadVersion)return;
                var query=_search.Text?.Trim()??"";
                var rows=brands.Where(x=>(x.Brand??"").Contains(query,StringComparison.OrdinalIgnoreCase)||x.Id.ToString().Contains(query))
                    .OrderBy(x=>x.Brand).ThenBy(x=>x.Id).ToList();
                _count=rows.Count;_page=Math.Clamp(page,0,Math.Max(0,(_count-1)/PageSize));_rows.ItemsSource=rows.Skip(_page*PageSize).Take(PageSize).ToList();
            }
            else if(_tags is not null)
            {
                var result=await _tags.GetProductTagsAsync(_search.Text,Math.Max(0,page)+1,PageSize,CancellationToken.None);
                if(version!=_loadVersion)return;
                _count=result.TotalCount;_page=result.Page-1;_rows.ItemsSource=result.Items;
            }
            else if(_categories)
            {
                var types=await _environment.CatalogService.GetCatalogTypeAsync();if(version!=_loadVersion)return;
                var query=_search.Text?.Trim()??"";
                var rows=types.Where(x=>x.Type.Contains(query,StringComparison.OrdinalIgnoreCase)||x.Id.ToString().Contains(query))
                    .OrderBy(x=>x.DisplayOrder).ThenBy(x=>x.Type).ThenBy(x=>x.Id).ToList();
                _count=rows.Count;_page=Math.Clamp(page,0,Math.Max(0,(_count-1)/PageSize));_rows.ItemsSource=rows.Skip(_page*PageSize).Take(PageSize).ToList();
            }
            else
            {
                var result=await _environment.CatalogService.GetCatalogPageAsync(_search.Text,"product",null,null,Math.Max(0,page),PageSize,true);
                if(version!=_loadVersion)return;
                _count=result.Count;_page=result.PageIndex;_rows.ItemsSource=result.Data;
            }
            _summary.Text=$"共 {_count} 条 · 第 {_page+1} / {Math.Max(1,(_count-1)/PageSize+1)} 页";
        }
        catch(Exception ex){if(version==_loadVersion)_message.Text=ex is HttpRequestException?"加载失败，请检查网络后刷新。":ex.Message;}
        finally{if(version==_loadVersion)SetBusy(false);}
    }
    private void SetBusy(bool busy)
    {
        _busy.IsVisible=_busy.IsRunning=busy;_refresh.IsEnabled=_search.IsEnabled=!busy;
        _previous.IsEnabled=!busy&&_page>0;_next.IsEnabled=!busy&&(_page+1)*PageSize<_count;
    }
}
