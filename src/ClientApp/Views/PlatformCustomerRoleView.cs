using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

public sealed class PlatformCustomerRoleView:ContentPageBase
{
    private readonly ICustomerRoleService _service;
    private readonly SearchBar _search=new(){Placeholder="搜索角色名称或编号"};
    private readonly Button _refresh=new(){Text="刷新"};
    private readonly Label _message=new(){LineBreakMode=LineBreakMode.WordWrap};
    private readonly Label _summary=new();
    private readonly ActivityIndicator _busy=new(){IsVisible=false};
    private readonly CollectionView _rows=new(){SelectionMode=SelectionMode.None,EmptyView=new Label{Text="暂无匹配的客户角色。",Padding=12}};
    private List<CustomerRoleSummary> _all=[];
    private int _version;
    public PlatformCustomerRoleView(ICustomerRoleService service)
    {
        _service=service;Title="客户角色";
        _rows.ItemTemplate=new DataTemplate(()=>
        {
            var name=new Label{FontSize=14,FontAttributes=FontAttributes.Bold};name.SetBinding(Label.TextProperty,nameof(CustomerRoleSummary.Name));
            var id=new Label{FontSize=12};id.SetBinding(Label.TextProperty,new Binding(nameof(CustomerRoleSummary.Id),stringFormat:"编号：{0}"));
            var count=new Label{FontSize=12};count.SetBinding(Label.TextProperty,new Binding(nameof(CustomerRoleSummary.MemberCount),stringFormat:"关联账号数：{0}"));
            var normalized=new Label{FontSize=12};normalized.SetBinding(Label.TextProperty,new Binding(nameof(CustomerRoleSummary.NormalizedName),stringFormat:"标准名称：{0}"));
            var appoint=new Button {Text="任命",FontSize=14,HorizontalOptions=LayoutOptions.Start,MinimumHeightRequest=44,AutomationId="AppointCommunityCaptain"};
            appoint.SetBinding(IsVisibleProperty,nameof(CustomerRoleSummary.CanAppointCaptain));
            appoint.Clicked+=async(_,_)=>await Shell.Current.GoToAsync("CommunityCaptainWorkspace?section="+Uri.EscapeDataString("辖区与任命"));
            return new Border{Padding=12,Margin=new Thickness(0,0,0,6),Stroke=Colors.LightGray,
                Content=new VerticalStackLayout{Spacing=6,Children={name,id,count,normalized,appoint}}};
        });
        _search.TextChanged+=(_,_)=>Filter();_refresh.Clicked+=async(_,_)=>await LoadAsync();
        var toolbar=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=8};
        toolbar.Add(_search);toolbar.Add(_refresh,1);
        var status=new VerticalStackLayout{Spacing=4,Children={_message,_busy}};
        var grid=new Grid{Padding=16,RowSpacing=12,RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)]};
        grid.Add(toolbar);grid.Add(status,0,1);grid.Add(_rows,0,2);grid.Add(_summary,0,3);Content=grid;
        AdminNavigationHost.WrapChild(this,"customer-roles");
    }
    private void Filter()
    {
        var query=_search.Text?.Trim()??"";
        var rows=_all.Where(role=>(role.Name??"").Contains(query,StringComparison.OrdinalIgnoreCase)
            ||role.Id.Contains(query,StringComparison.OrdinalIgnoreCase)).ToList();
        _rows.ItemsSource=rows;_summary.Text=$"共 {_all.Count} 个角色 · 当前显示 {rows.Count} 个";
    }
    protected override async void OnAppearing(){base.OnAppearing();await LoadAsync();}
    protected override void OnDisappearing(){_version++;base.OnDisappearing();}
    private async Task LoadAsync()
    {
        var version=++_version;_refresh.IsEnabled=false;_busy.IsVisible=_busy.IsRunning=true;_message.Text="";
        try
        {
            var rows=await _service.GetCustomerRolesAsync(CancellationToken.None);
            if(version!=_version)return;_all=rows;Filter();
        }
        catch(Exception ex){if(version==_version)_message.Text=ex is HttpRequestException?"角色加载失败，请检查网络后刷新。":ex.Message;}
        finally{if(version==_version){_refresh.IsEnabled=true;_busy.IsVisible=_busy.IsRunning=false;}}
    }
}
