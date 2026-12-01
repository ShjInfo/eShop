using System.Collections.ObjectModel;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public sealed record ShopCategoryParentChoice(long Id,string Name);
public sealed record ShopCategoryTreeRow(ShopMetadataFacet Category,int Depth,bool HasChildren,bool IsExpanded)
{
    public Thickness Indent=>new(Depth*20,0,0,0);
    public string ToggleText=>HasChildren?(IsExpanded?"▾":"▸"):"·";
}

public partial class PlatformCategoryTreeRow(CatalogType category,int depth,bool hasChildren,bool isExpanded,bool isSelected):ObservableObject
{
    public CatalogType Category {get;}=category;
    public int Depth {get;}=depth;
    public bool HasChildren {get;}=hasChildren;
    public bool IsExpanded {get;}=isExpanded;
    [ObservableProperty] private bool _isSelected=isSelected;
    partial void OnIsSelectedChanged(bool value)=>OnPropertyChanged(nameof(SelectionText));
    public Thickness Indent=>new(Depth*20,0,0,0);
    public string ToggleText=>HasChildren?(IsExpanded?"▾":"▸"):"·";
    public string SelectionText=>IsSelected?"已选择":"选择";
}

public partial class ShopProductMetadataViewModel(IShopWorkspaceService service,INavigationService navigation,IDialogService dialogs=null,IAppEnvironmentService environment=null):ViewModelBase(navigation)
{
    private readonly List<ShopMetadataFacet> _allCategories=[];
    private readonly HashSet<long> _collapsedCategories=[];
    public ObservableCollection<ShopCategoryTreeRow> CategoryRows {get;}=[];
    public ObservableCollection<ShopCategoryParentChoice> ParentCategoryOptions {get;}=[new(0,"无（顶级分类）")];
    [ObservableProperty] private ShopCategoryParentChoice _selectedParentCategory=new(0,"无（顶级分类）");
    [ObservableProperty] private ShopCategoryParentChoice _copyParentCategory=new(0,"无（顶级分类）");
    private HashSet<long> Descendants(long id)
    {
        var ids=new HashSet<long>{id};var queue=new Queue<long>();queue.Enqueue(id);
        while(queue.Count>0){var parent=queue.Dequeue();foreach(var child in _allCategories.Where(x=>x.ParentId==parent))if(ids.Add(child.Id))queue.Enqueue(child.Id);}
        return ids;
    }
    private void PrepareParentOptions(long? editingId=null,long? parentId=null)
    {
        var excluded=editingId.HasValue?Descendants(editingId.Value):[];
        ParentCategoryOptions.Clear();ParentCategoryOptions.Add(new(0,"无（顶级分类）"));
        foreach(var category in _allCategories.Where(x=>!excluded.Contains(x.Id)).OrderBy(x=>x.DisplayPath))ParentCategoryOptions.Add(new(category.Id,category.DisplayPath));
        SelectedParentCategory=ParentCategoryOptions.FirstOrDefault(x=>x.Id==(parentId??0))??ParentCategoryOptions[0];
        CopyParentCategory=ParentCategoryOptions[0];
    }
    private void RebuildCategoryRows()
    {
        var byId=_allCategories.ToDictionary(x=>x.Id);var included=new HashSet<long>();
        foreach(var node in _allCategories.Where(x=>string.IsNullOrWhiteSpace(SearchText)||x.DisplayPath.Contains(SearchText.Trim(),StringComparison.OrdinalIgnoreCase)))
        {
            var current=node;while(included.Add(current.Id)&&current.ParentId.HasValue&&byId.TryGetValue(current.ParentId.Value,out var parent))current=parent;
        }
        CategoryRows.Clear();Items.Clear();var visited=new HashSet<long>();
        void Add(ShopMetadataFacet category,int depth,bool visible)
        {
            if(!visited.Add(category.Id)||!included.Contains(category.Id))return;
            var children=_allCategories.Where(x=>x.ParentId==category.Id).OrderBy(x=>x.Name).ToList();
            var expanded=!_collapsedCategories.Contains(category.Id)||!string.IsNullOrWhiteSpace(SearchText);
            Items.Add(category);if(visible)CategoryRows.Add(new(category,depth,children.Count>0,expanded));
            foreach(var child in children)Add(child,depth+1,visible&&expanded);
        }
        foreach(var root in _allCategories.Where(x=>!x.ParentId.HasValue||!byId.ContainsKey(x.ParentId.Value)).OrderBy(x=>x.Name))Add(root,0,true);
        _count=Items.Count;NotifyPaging();
    }
    [RelayCommand] private void ToggleCategory(ShopCategoryTreeRow row)
    {
        if(row is null||!row.HasChildren)return;
        if(!_collapsedCategories.Add(row.Category.Id))_collapsedCategories.Remove(row.Category.Id);RebuildCategoryRows();
    }
    [RelayCommand] private void AddChild(ShopMetadataFacet parent)
    {
        if(!CanManage||!IsCategoryPage||parent is null||!_allCategories.Any(x=>x.Id==parent.Id))return;
        Add();SelectedParentCategory=ParentCategoryOptions.First(x=>x.Id==parent.Id);_collapsedCategories.Remove(parent.Id);
    }
    private readonly HashSet<int> _collapsedPlatformCategories=[];
    public ObservableCollection<PlatformCategoryTreeRow> PlatformCategoryRows {get;}=[];
    private void RebuildPlatformCategoryRows()
    {
        PlatformCategoryRows.Clear();var ids=PlatformCategories.Select(x=>x.Id).ToHashSet();var seen=new HashSet<int>();
        var children=PlatformCategories.ToLookup(x=>x.ParentId??0);
        void Add(CatalogType category,int depth)
        {
            if(!seen.Add(category.Id))return;
            var descendants=children[category.Id].OrderBy(x=>x.DisplayOrder).ThenBy(x=>x.Type).ToList();
            var expanded=!_collapsedPlatformCategories.Contains(category.Id);
            PlatformCategoryRows.Add(new(category,depth,descendants.Count>0,expanded,SelectedPlatformCategory?.Id==category.Id));
            if(expanded)foreach(var child in descendants)Add(child,depth+1);
        }
        foreach(var root in PlatformCategories.Where(x=>x.ParentId is null or 0||!ids.Contains(x.ParentId.Value)).OrderBy(x=>x.DisplayOrder).ThenBy(x=>x.Type))Add(root,0);
    }
    [RelayCommand] private void TogglePlatformCategory(PlatformCategoryTreeRow row)
    {
        if(!CanManage||!IsPlatformCategoryPickerVisible||row is null||!row.HasChildren||!PlatformCategories.Contains(row.Category))return;
        if(!_collapsedPlatformCategories.Add(row.Category.Id))_collapsedPlatformCategories.Remove(row.Category.Id);
        RebuildPlatformCategoryRows();
    }
    [RelayCommand] private void SelectPlatformCategory(PlatformCategoryTreeRow row)
    {
        if(!CanManage||!IsPlatformCategoryPickerVisible||row is null||!PlatformCategories.Contains(row.Category))return;
        if(!ReferenceEquals(SelectedPlatformCategory,row.Category))SelectedPlatformCategory=row.Category;
    }
    public ObservableCollection<CatalogType> PlatformCategories {get;}=[];
    [ObservableProperty] private bool _isPlatformCategoryPickerVisible;
    [ObservableProperty] private CatalogType _selectedPlatformCategory;
    [ObservableProperty] private string _copiedCategoryName="";
    public bool IsCategoryPage=>_kind=="categories";
    public string PlatformCopySummary=>SelectedPlatformCategory is null?"请选择要复制的分类，包含其全部子分类。":$"将复制 {PlatformSubtree().Count} 个分类（包含全部子分类），保留层级关系。";
    private List<CatalogType> PlatformSubtree()
    {
        var result=new List<CatalogType>();if(SelectedPlatformCategory is null)return result;
        var seen=new HashSet<int>();var queue=new Queue<CatalogType>();queue.Enqueue(SelectedPlatformCategory);
        while(queue.Count>0)
        {
            var node=queue.Dequeue();if(!seen.Add(node.Id))continue;
            result.Add(node);foreach(var child in PlatformCategories.Where(x=>x.ParentId==node.Id).OrderBy(x=>x.DisplayOrder).ThenBy(x=>x.Type))queue.Enqueue(child);
        }
        return result;
    }
    partial void OnSelectedPlatformCategoryChanged(CatalogType value)
    {
        CopiedCategoryName=value?.Type??"";OnPropertyChanged(nameof(PlatformCopySummary));
        if(PlatformCategoryRows.Count==0)RebuildPlatformCategoryRows();
        else foreach(var row in PlatformCategoryRows)row.IsSelected=value?.Id==row.Category.Id;
    }
    [RelayCommand] private Task OpenPlatformCategoriesAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null||!IsCategoryPage)return;
        IsEditing=false;_editingId=null;PrepareParentOptions();IsPlatformCategoryPickerVisible=true;PlatformCategories.Clear();PlatformCategoryRows.Clear();_collapsedPlatformCategories.Clear();SelectedPlatformCategory=null;CopiedCategoryName="";
        if(environment?.CatalogService is null){Message="平台分类服务暂不可用，请稍后重试。";return;}
        var shopId=CurrentShop.Id;
        var categories=await environment.CatalogService.GetCatalogTypeAsync().WaitAsync(ct);
        ct.ThrowIfCancellationRequested();if(CurrentShop?.Id!=shopId||!IsPlatformCategoryPickerVisible)return;
        var available=(categories??[]).Where(x=>x.Id>0&&!string.IsNullOrWhiteSpace(x.Type)).GroupBy(x=>x.Id).Select(x=>x.First()).ToDictionary(x=>x.Id);
        string Path(CatalogType category,HashSet<int> visited)
        {
            if(!visited.Add(category.Id))throw new InvalidOperationException("平台分类包含循环父子关系，请联系平台管理员修正。");
            return category.ParentId is >0&&available.TryGetValue(category.ParentId.Value,out var parent)?Path(parent,visited)+" / "+category.Type.Trim():category.Type.Trim();
        }
        var choices=available.Values.Select(category=>new CatalogType{Id=category.Id,Type=category.Type.Trim(),DisplayOrder=category.DisplayOrder,ParentId=category.ParentId,Path=Path(category,[])}).OrderBy(x=>x.DisplayPath).ToList();
        foreach(var choice in choices)PlatformCategories.Add(choice);
        RebuildPlatformCategoryRows();
        OnPropertyChanged(nameof(PlatformCopySummary));
        if(PlatformCategories.Count==0)Message="平台暂无可复制的商品分类。";
    });
    [RelayCommand] private void ClosePlatformCategories(){if(!IsWorking)IsPlatformCategoryPickerVisible=false;}
    [RelayCommand] private Task CopyPlatformCategoryAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null||!IsCategoryPage||!IsPlatformCategoryPickerVisible)return;
        if(SelectedPlatformCategory is null||!PlatformCategories.Contains(SelectedPlatformCategory)){Message="请先选择平台商品分类。";return;}
        if(string.IsNullOrWhiteSpace(CopiedCategoryName)||CopiedCategoryName.Trim().Length>400){Message="分类名称不能为空且最多 400 字。";return;}
        var nodes=PlatformSubtree().Select(x=>new ShopCategoryCopyNode(x.Id,x.Id==SelectedPlatformCategory.Id?null:x.ParentId,x.Type)).ToArray();
        var copied=await service.CopyShopCategoryTreeAsync(CurrentShop.Id,new(SelectedPlatformCategory.Id,CopyParentCategory?.Id??0,CopiedCategoryName.Trim(),nodes),ct);
        if(CopyParentCategory?.Id is >0)_collapsedCategories.Remove(CopyParentCategory.Id);
        ct.ThrowIfCancellationRequested();IsPlatformCategoryPickerVisible=false;SearchText="";await LoadAsync(0,ct);
        Message=$"已复制 {copied.Count} 个分类并保留树形结构，可在本店独立编辑。"+(copied.RenamedCount>0?$"其中 {copied.RenamedCount} 个同名分类已添加副本后缀。":"");
    });
    private const int PageSize=50;
    private string _kind="categories";
    private int? _requestedShop;
    private int _page;
    private long _count;
    private CancellationTokenSource _lifetime=new();
    public ObservableCollection<ShopMetadataFacet> Items {get;}=[];
    public ObservableCollection<ShopDirectoryEntry> Shops {get;}=[];
    [ObservableProperty] private ShopDirectoryEntry _currentShop;
    [ObservableProperty] private string _searchText="";
    [ObservableProperty] private string _message="";
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _editName="";
    private long? _editingId;
    public bool CanManage=>CurrentShop is not null&&!IsWorking;
    public string EditorTitle=>_editingId.HasValue?"编辑名称":"新增资料";
    partial void OnCurrentShopChanged(ShopDirectoryEntry value){OnPropertyChanged(nameof(CanManage));OnPropertyChanged(nameof(HasMultipleShops));}
    public string Title=>_kind switch{"brands"=>"商品品牌","tags"=>"商品标签",_=>"商品分类"};
    public string Section=>_kind switch{"brands"=>"shop-product-brands","tags"=>"shop-product-tags",_=>"shop-product-categories"};
    public bool HasMultipleShops=>CurrentShop is null&&Shops.Count>1;
    public string PageText=>IsCategoryPage?$"共 {_count} 个分类":$"共 {_count} 条 · 第 {_page+1} / {Math.Max(1,(_count+PageSize-1)/PageSize)} 页";
    public bool CanPrevious=>!IsCategoryPage&&!IsWorking&&_page>0;
    public bool CanNext=>!IsCategoryPage&&!IsWorking&&(_page+1)*PageSize<_count;
    partial void OnIsWorkingChanged(bool value){NotifyPaging();OnPropertyChanged(nameof(CanManage));}
    private void NotifyPaging(){OnPropertyChanged(nameof(PageText));OnPropertyChanged(nameof(CanPrevious));OnPropertyChanged(nameof(CanNext));}
    public override void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        var kind=query.TryGetValue("kind",out var value)?value as string:null;
        _kind=kind is "brands" or "tags"?kind:"categories";
        _requestedShop=query.TryGetValue("shopId",out var id)?Convert.ToInt32(id):null;
        OnPropertyChanged(nameof(Title));OnPropertyChanged(nameof(Section));OnPropertyChanged(nameof(IsCategoryPage));
    }
    public override Task InitializeAsync()=>RunAsync(async ct=>
    {
        IsEditing=false;IsPlatformCategoryPickerVisible=false;PlatformCategories.Clear();PlatformCategoryRows.Clear();_collapsedPlatformCategories.Clear();SelectedPlatformCategory=null;_allCategories.Clear();CategoryRows.Clear();_collapsedCategories.Clear();Items.Clear();Shops.Clear();CurrentShop=null;_count=0;_page=0;
        foreach(var shop in await service.GetStoreDirectoryAsync(true,ct))if(shop.CanManage)Shops.Add(shop);
        OnPropertyChanged(nameof(HasMultipleShops));
        var selection=ShopWorkspaceSelection.Resolve(Shops.ToArray(),_requestedShop);
        CurrentShop=selection.Selected;
        if(CurrentShop is not null)await LoadAsync(0,ct);
        else Message=selection.Message;
    });
    public void Stop()=>_lifetime.Cancel();
    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if(IsWorking)return;
        if(_lifetime.IsCancellationRequested){_lifetime.Dispose();_lifetime=new();}
        IsWorking=true;Message="";
        try{await action(_lifetime.Token);}
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){Message=ex.Message;}
        finally{IsWorking=false;}
    }
    private async Task LoadAsync(int page,CancellationToken ct)
    {
        if(CurrentShop is null)return;
        if(IsCategoryPage)
        {
            var categories=new List<ShopMetadataFacet>();var index=0;
            while(true)
            {
                var batch=await service.GetShopMetadataAsync(CurrentShop.Id,"categories","",index++,100,ct);ct.ThrowIfCancellationRequested();categories.AddRange(batch.Data);
                if(batch.Data.Count==0||categories.Count>=batch.Count)break;
            }
            _allCategories.Clear();_allCategories.AddRange(categories);_page=0;PrepareParentOptions();RebuildCategoryRows();
            if(Items.Count==0)Message="暂无匹配分类，可新增顶级分类或从平台复制。";return;
        }
        var result=await service.GetShopMetadataAsync(CurrentShop.Id,_kind,SearchText,page,PageSize,ct);
        ct.ThrowIfCancellationRequested();Items.Clear();foreach(var row in result.Data)Items.Add(row);
        _page=result.PageIndex;_count=result.Count;NotifyPaging();
        if(Items.Count==0)Message="暂无匹配的资料，可新增资料或从平台模板复制商品。";
    }
    [RelayCommand] private Task RefreshAsync()=>RunAsync(ct=>LoadAsync(0,ct));
    [RelayCommand] private Task PreviousAsync()=>CanPrevious?RunAsync(ct=>LoadAsync(_page-1,ct)):Task.CompletedTask;
    [RelayCommand] private Task NextAsync()=>CanNext?RunAsync(ct=>LoadAsync(_page+1,ct)):Task.CompletedTask;
    [RelayCommand] private void Add()
    {
        if(!CanManage)return;
        IsPlatformCategoryPickerVisible=false;_editingId=null;EditName="";Message="";if(IsCategoryPage)PrepareParentOptions();OnPropertyChanged(nameof(EditorTitle));IsEditing=true;
    }
    [RelayCommand] private void Edit(ShopMetadataFacet item)
    {
        if(!CanManage||item is null||item.Id<=0||!Items.Contains(item))return;
        IsPlatformCategoryPickerVisible=false;_editingId=item.Id;EditName=item.Name;if(IsCategoryPage)PrepareParentOptions(item.Id,item.ParentId);OnPropertyChanged(nameof(EditorTitle));IsEditing=true;
    }
    [RelayCommand] private void CancelEdit(){if(!IsWorking)IsEditing=false;}
    [RelayCommand] private Task SaveAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null||!IsEditing)return;
        if(string.IsNullOrWhiteSpace(EditName)||EditName.Trim().Length>400){Message="名称不能为空且最多 400 字。";return;}
        var creating=!_editingId.HasValue;
        if(IsCategoryPage)await service.SaveShopMetadataAsync(CurrentShop.Id,_kind,_editingId,EditName.Trim(),SelectedParentCategory?.Id??0,ct);
        else await service.SaveShopMetadataAsync(CurrentShop.Id,_kind,_editingId,EditName.Trim(),ct);
        if(creating)SearchText="";
        if(SelectedParentCategory?.Id is >0)_collapsedCategories.Remove(SelectedParentCategory.Id);
        IsEditing=false;_editingId=null;await LoadAsync(0,ct);Message="资料已保存，关联商品已同步更新。";
    });
    [RelayCommand] private Task DeleteAsync(ShopMetadataFacet item)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||item is null||item.Id<=0||!Items.Contains(item)||dialogs is null)return;
        if(!await dialogs.ShowConfirmationAsync($"确定删除“{item.Name}”？将解除商品的对应关联，商品本身会保留。","删除资料","删除","取消"))return;
        ct.ThrowIfCancellationRequested();
        await service.DeleteShopMetadataAsync(CurrentShop.Id,_kind,item.Id,ct);
        IsEditing=false;await LoadAsync(0,ct);Message="资料已删除，商品已保留。";
    });
    public Task SelectShopAsync(ShopDirectoryEntry shop)=>RunAsync(async ct=>
    {
        if(!Shops.Contains(shop))return;
        IsEditing=false;IsPlatformCategoryPickerVisible=false;PlatformCategories.Clear();PlatformCategoryRows.Clear();_collapsedPlatformCategories.Clear();SelectedPlatformCategory=null;_allCategories.Clear();CategoryRows.Clear();_collapsedCategories.Clear();CurrentShop=shop;Items.Clear();_count=0;_page=0;await LoadAsync(0,ct);
    });
}
