using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class ShopCategorySelectionViewModel : ObservableObject
{
    public string SelectionTitle {get;}
    public string SearchPlaceholder {get;}
    public string ClearText {get;}
    public const int PageSize = 25;
    private readonly ApplicationCategoryOption[] _categories;
    private ApplicationCategoryOption[] _filtered;
    private int _page;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private IReadOnlyList<ApplicationCategoryOption> _visibleCategories = Array.Empty<ApplicationCategoryOption>();
    public bool CanGoPrevious => _page > 0;
    public bool CanGoNext => (_page + 1) * PageSize < _filtered.Length;
    public string PageText => _filtered.Length == 0 ? "没有匹配的项目，请更换关键词。" : $"共 {_filtered.Length} 项 · 第 {_page + 1}/{Math.Max(1, (_filtered.Length + PageSize - 1) / PageSize)} 页";

    public ShopCategorySelectionViewModel(IEnumerable<ApplicationCategoryOption> categories,string title="选择店铺分类",string placeholder="输入分类名称或编号搜索",string clearText="不选择分类")
    {
        SelectionTitle=title;SearchPlaceholder=placeholder;ClearText=clearText;
        _categories = categories.ToArray();
        _filtered = _categories;
        UpdatePage();
    }
    partial void OnSearchTextChanged(string value)
    {
        var query = value?.Trim() ?? "";
        _filtered = query.Length == 0 ? _categories : _categories.Where(x =>
            x.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || x.Id.ToString().Contains(query, StringComparison.Ordinal)).ToArray();
        _page = 0;
        UpdatePage();
    }
    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    private void Previous() { _page--; UpdatePage(); }
    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void Next() { _page++; UpdatePage(); }
    private void UpdatePage()
    {
        VisibleCategories = _filtered.Skip(_page * PageSize).Take(PageSize).ToArray();
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }
}
