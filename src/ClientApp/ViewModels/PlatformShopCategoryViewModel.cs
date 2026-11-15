using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class PlatformShopCategoryViewModel(IShopCategoryManagementService service, INavigationService navigation) : ViewModelBase(navigation)
{
    private List<ManagedShopCategory> _all = [];
    private readonly HashSet<int> _expanded = [];
    private CancellationTokenSource _lifetime = new();
    [ObservableProperty] private IReadOnlyList<ShopCategoryTreeNode> _visibleNodes = Array.Empty<ShopCategoryTreeNode>();
    [ObservableProperty] private ManagedShopCategory _selectedCategory;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _categoryName = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string _displayOrder = "0";
    [ObservableProperty] private bool _published;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private string _message = "";
    public bool HasSelection => SelectedCategory is not null;
    public string TreeSummary => string.IsNullOrWhiteSpace(SearchText)
        ? $"共 {_all.Count} 个分类 · 当前显示 {VisibleNodes.Count} 个"
        : $"匹配 {_all.Count(Matches)} 个分类 · 同时显示上级分类";
    public override Task InitializeAsync()
    {
        if (_lifetime.IsCancellationRequested) { _lifetime.Dispose(); _lifetime = new(); }
        return RefreshAsync();
    }
    public void Stop() => _lifetime.Cancel();
    private bool Matches(ManagedShopCategory category) => category.Name.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase)
        || category.Id.ToString().Contains(SearchText.Trim());
    partial void OnSearchTextChanged(string value) => UpdateTree();
    private void UpdateTree()
    {
        var byId = _all.ToDictionary(x => x.Id);
        var children = _all.Where(x => x.ParentCategoryId.HasValue && byId.ContainsKey(x.ParentCategoryId.Value) && x.ParentCategoryId != x.Id)
            .GroupBy(x => x.ParentCategoryId.Value).ToDictionary(x => x.Key,
                x => x.OrderBy(c => c.DisplayOrder).ThenBy(c => c.Name).ThenBy(c => c.Id).ToList());
        var searching = !string.IsNullOrWhiteSpace(SearchText);
        var included = new HashSet<int>();
        if (searching)
        {
            foreach (var match in _all.Where(Matches))
            {
                var current = match;
                var ancestors = new HashSet<int>();
                while (ancestors.Add(current.Id))
                {
                    included.Add(current.Id);
                    if (current.ParentCategoryId is not int parent || !byId.TryGetValue(parent, out current)) break;
                }
            }
        }

        var rows = new List<ShopCategoryTreeNode>();
        var visited = new HashSet<int>();
        // Visit even collapsed descendants so they are not mistaken for orphan roots below.
        void Visit(ManagedShopCategory category, int depth, bool visible)
        {
            if (!visited.Add(category.Id)) return;
            if (searching && !included.Contains(category.Id)) return;
            var hasChildren = children.TryGetValue(category.Id, out var descendants);
            var expanded = hasChildren && (searching || _expanded.Contains(category.Id));
            if (visible) rows.Add(new(category, depth, hasChildren, expanded, !searching,
                () => { if (!_expanded.Add(category.Id)) _expanded.Remove(category.Id); UpdateTree(); },
                () => SelectedCategory = category));
            if (hasChildren)
                foreach (var child in descendants) Visit(child, depth + 1, visible && expanded);
        }

        var sorted = _all.OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name).ThenBy(x => x.Id).ToList();
        foreach (var root in sorted.Where(x => x.ParentCategoryId is not int parent || parent == x.Id || !byId.ContainsKey(parent)))
            Visit(root, 0, true);
        // Historical missing parents and cycles remain reachable without infinite recursion.
        foreach (var remaining in sorted.Where(x => !visited.Contains(x.Id))) Visit(remaining, 0, true);
        var visibleAncestors = new List<ShopCategoryTreeNode>();
        for(var i=0;i<rows.Count;i++)
        {
            var row=rows[i];var next=i+1;
            while(next<rows.Count&&rows[next].Depth>row.Depth)next++;
            var hasFollowingSibling=next<rows.Count&&rows[next].Depth==row.Depth;
            while(visibleAncestors.Count>row.Depth)visibleAncestors.RemoveAt(visibleAncestors.Count-1);
            row.ConfigureConnections(hasFollowingSibling,i+1<rows.Count&&rows[i+1].Depth>row.Depth,visibleAncestors.Where(x=>x.Depth>0&&x.HasFollowingSibling)
                .Select(x=>x.Depth-1).ToArray());
            visibleAncestors.Add(row);
        }
        VisibleNodes = rows;
        OnPropertyChanged(nameof(TreeSummary));
    }
    partial void OnSelectedCategoryChanged(ManagedShopCategory value)
    {
        CategoryName = value?.Name ?? ""; Description = value?.Description ?? "";
        DisplayOrder = value?.DisplayOrder.ToString() ?? "0"; Published = value?.Published ?? false;
        OnPropertyChanged(nameof(HasSelection));
    }
    [RelayCommand] private void ExpandAll() { foreach (var category in _all) _expanded.Add(category.Id); UpdateTree(); }
    [RelayCommand] private void CollapseAll() { _expanded.Clear(); UpdateTree(); }
    [RelayCommand] private void CancelEdit() => SelectedCategory = null;
    [RelayCommand] private async Task RefreshAsync()
    {
        if (IsWorking) return;
        IsWorking = true; Message = "";
        try
        {
            var result = await service.GetShopCategoriesAsync(_lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            _all = result; SelectedCategory = null; UpdateTree();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { Message = ex is HttpRequestException ? "分类加载失败，请检查网络后刷新。" : ex.Message; }
        finally { IsWorking = false; }
    }
    [RelayCommand] private async Task SaveAsync()
    {
        if (IsWorking || SelectedCategory is null) return;
        if (string.IsNullOrWhiteSpace(CategoryName) || CategoryName.Trim().Length > 200)
        { Message = "分类名称不能为空且不能超过 200 字。"; return; }
        if (!int.TryParse(DisplayOrder, out var order) || order < 0)
        { Message = "排序必须为非负整数。"; return; }
        if (Description.Length > 4000) { Message = "分类说明不能超过 4000 字。"; return; }
        IsWorking = true; Message = "";
        try
        {
            var result = await service.UpdateShopCategoryAsync(SelectedCategory.Id,
                new(CategoryName.Trim(), Description, Published, order, SelectedCategory.UpdatedOnUtc), _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            _all[_all.FindIndex(x => x.Id == result.Id)] = result;
            _all = _all.OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name).ThenBy(x => x.Id).ToList();
            UpdateTree(); SelectedCategory = result; Message = "店铺分类已保存。";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) { Message = ex is HttpRequestException ? "保存失败，请检查网络后刷新确认。" : ex.Message; }
        finally { IsWorking = false; }
    }
}

public sealed class ShopCategoryTreeNode
{
    public const int LevelIndent=28;
    public ManagedShopCategory Category { get; }
    public int Depth { get; }
    // Apply depth inside the row: CollectionView can ignore margins on its item root on Windows.
    public Thickness ContentPadding => new(4 + Depth * LevelIndent, 4, 4, 4);
    public bool HasFollowingSibling{get;private set;}
    public bool HasVisibleChildren{get;private set;}
    public IReadOnlyList<int> ContinuingAncestorLevels{get;private set;}=Array.Empty<int>();
    internal void ConfigureConnections(bool hasFollowingSibling,bool hasVisibleChildren,IReadOnlyList<int> continuingAncestorLevels)
    {
        HasFollowingSibling=hasFollowingSibling;HasVisibleChildren=hasVisibleChildren;ContinuingAncestorLevels=continuingAncestorLevels;
    }
    public bool HasChildren { get; }
    public bool IsExpanded { get; }
    public bool CanToggle { get; }
    public string Chevron => IsExpanded ? "▾" : "▸";
    public string ToggleDescription => $"{(IsExpanded ? "折叠" : "展开")}{Category.Name}";
    public IRelayCommand ToggleCommand { get; }
    public IRelayCommand EditCommand { get; }
    public ShopCategoryTreeNode(ManagedShopCategory category, int depth, bool hasChildren, bool expanded,
        bool canToggle, Action toggle, Action edit)
    {
        Category = category; Depth = depth; HasChildren = hasChildren; IsExpanded = expanded;
        CanToggle = hasChildren && canToggle;
        ToggleCommand = new RelayCommand(toggle, () => CanToggle);
        EditCommand = new RelayCommand(edit);
    }
}
