using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels.Base;
using eShop.StoreCommerce;

namespace eShop.ClientApp.ViewModels;

public partial class ShopProductReviewsViewModel(ShopRegistrationService service, INavigationService navigation, IDialogService dialogs)
    : ViewModelBase(navigation)
{
    private CancellationTokenSource _lifetime = new();
    private int _shopId;
    private int _productId;
    private int _page;
    public int[] PageSizes { get; } = [10, 20, 30, 50];
    [ObservableProperty] private int _pageSizeIndex = 2;
    private long _totalPages;
    private string _appliedProductName = "";
    private int? _appliedRating;
    private bool? _appliedReplied;
    private DateTimeOffset? _appliedFrom;
    private DateTimeOffset? _appliedUntil;
    private bool _appliedOldestFirst;
    public string[] TimeSortOptions { get; } = ["最新优先", "最早优先"];
    [ObservableProperty] private int _timeSortIndex;
    private Guid _replyReviewId;
    [ObservableProperty] private bool _isManagement;
    public string[] Scores { get; } = ["不评分", "1 分", "2 分", "3 分", "4 分", "5 分"];
    public string[] RatingFilters { get; } = ["全部评分", "未评分", "1 分", "2 分", "3 分", "4 分", "5 分"];
    public string[] ReplyFilters { get; } = ["全部回复状态", "已回复", "未回复"];
    [ObservableProperty] private int _replyFilterIndex;
    [ObservableProperty] private DateTime? _reviewStartDate;
    [ObservableProperty] private DateTime? _reviewEndDate;
    [ObservableProperty] private string _productNameFilter = "";
    [ObservableProperty] private int _ratingFilterIndex;
    [ObservableProperty] private ShopDirectoryEntry _currentShop;
    [ObservableProperty] private StoreProductReview[] _items = [];
    [ObservableProperty] private string _productName = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _comment = "";
    [ObservableProperty] private int _scoreIndex;
    [ObservableProperty] private bool _canComment;
    [ObservableProperty] private bool _canRate;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private bool _hasNext;
    [ObservableProperty] private bool _hasPrevious;
    [ObservableProperty] private string _pageSummary = "";
    [ObservableProperty] private string _jumpPage = "";
    [ObservableProperty] private string _jumpPageError = "";
    [ObservableProperty] private bool _isReplyEditorVisible;
    [ObservableProperty] private string _replyDraft = "";

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _shopId = query.TryGetValue("shopId", out var shop) && int.TryParse(shop?.ToString(), out var shopId) ? shopId : 0;
        _productId = query.TryGetValue("productId", out var product) && int.TryParse(product?.ToString(), out var productId) ? productId : 0;
        IsManagement = query.TryGetValue("manage", out var manage) && bool.TryParse(manage?.ToString(), out var value) && value;
    }

    public override Task InitializeAsync() => RunAsync(async ct =>
    {
        CurrentShop = null;
        Items = [];
        PageSummary = "";
        _totalPages = 0;
        JumpPage = JumpPageError = "";
        CanComment = CanRate = false;
        CancelReply();
        if (IsManagement)
        {
            var shops = (await service.GetStoreDirectoryAsync(true, ct)).Where(shop => shop.CanManage).ToArray();
            var selected = _shopId > 0 ? _shopId : CurrencyDisplayState.Current.LastShopId;
            CurrentShop = shops.FirstOrDefault(shop => shop.Id == selected)
                ?? (_shopId == 0 && shops.Length == 1 ? shops[0] : null);
        }
        await LoadAsync(0, ct, fillForm: true, applyFilters: true);
    });

    public void Stop() => _lifetime.Cancel();

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsWorking) return;
        if (_lifetime.IsCancellationRequested)
        {
            _lifetime.Dispose();
            _lifetime = new();
        }
        var ct = _lifetime.Token;
        IsWorking = true;
        Message = "";
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Message = ex.Message; }
        finally { IsWorking = false; }
    }

    private async Task LoadAsync(int page, CancellationToken ct, bool fillForm = false, bool applyFilters = false, int? pageSizeIndex = null)
    {
        if (IsManagement ? CurrentShop is null : _shopId <= 0 || _productId <= 0)
        {
            Message = IsManagement ? "请先进入要管理的店铺，再打开商品评价。" : "请选择要评价的商品。";
            return;
        }
        var productName = applyFilters ? ProductNameFilter?.Trim() ?? "" : _appliedProductName;
        int? rating = applyFilters ? (RatingFilterIndex > 0 ? RatingFilterIndex - 1 : null) : _appliedRating;
        bool? replied = applyFilters ? ReplyFilterIndex switch { 1 => true, 2 => false, _ => null } : _appliedReplied;
        if (IsManagement && applyFilters && ReviewStartDate?.Date > ReviewEndDate?.Date)
        {
            Message = "开始日期不能晚于结束日期。";
            return;
        }
        var from = applyFilters ? LocalDateBoundary(ReviewStartDate?.Date) : _appliedFrom;
        var until = applyFilters ? LocalDateBoundary(ReviewEndDate?.Date.AddDays(1)) : _appliedUntil;
        var oldestFirst = applyFilters ? TimeSortIndex == 1 : _appliedOldestFirst;
        var sizeIndex = pageSizeIndex ?? PageSizeIndex;
        var result = IsManagement
            ? await service.GetManagedReviewsAsync(CurrentShop.Id, page, ct, productName, rating, replied, from, until, oldestFirst, PageSizes[sizeIndex])
            : await service.GetProductReviewsAsync(_shopId, _productId, page, ct);
        ct.ThrowIfCancellationRequested();
        PageSizeIndex = sizeIndex;
        _appliedProductName = productName;
        _appliedRating = rating;
        _appliedReplied = replied;
        _appliedFrom = from;
        _appliedUntil = until;
        _appliedOldestFirst = oldestFirst;
        Items = result.Items;
        _page = result.PageIndex ?? page;
        _totalPages = result.TotalPages;
        JumpPage = JumpPageError = "";
        HasNext = result.HasNext;
        HasPrevious = _page > 0;
        PageSummary = result.PageIndex.HasValue
            ? $"第 {(result.TotalPages == 0 ? 0 : (long)_page + 1)} 页 / 共 {result.TotalPages} 页 · {result.TotalCount} 条评价"
            : "";
        ProductName = IsManagement ? CurrentShop.Name : result.ProductName;
        CanComment = !IsManagement && result.AllowsComments;
        CanRate = CanComment && result.AllowsRatings;
        if (fillForm)
        {
            Comment = result.OwnReview?.Comment ?? "";
            ScoreIndex = result.OwnReview?.Rating ?? 0;
        }
        if (!IsManagement && !CanComment) Message = "该商品未开放评论。";
    }

    private static DateTimeOffset? LocalDateBoundary(DateTime? date)
        => date is { } day ? DateTime.SpecifyKind(day, DateTimeKind.Local).ToUniversalTime() : null;

    [RelayCommand] private Task ClearReviewDatesAsync()
    {
        if (IsWorking) return Task.CompletedTask;
        ReviewStartDate = ReviewEndDate = null;
        return RefreshAsync();
    }

    [RelayCommand] private Task ResetFiltersAsync()
    {
        if (!IsManagement || IsWorking) return Task.CompletedTask;
        ProductNameFilter = "";
        RatingFilterIndex = ReplyFilterIndex = TimeSortIndex = 0;
        return ClearReviewDatesAsync();
    }

    [RelayCommand] private Task RefreshAsync() => RunAsync(ct => LoadAsync(0, ct, fillForm: true, applyFilters: true));
    [RelayCommand] private Task PreviousAsync() => HasPrevious ? RunAsync(ct => LoadAsync(_page - 1, ct)) : Task.CompletedTask;
    [RelayCommand] private Task NextAsync() => HasNext ? RunAsync(ct => LoadAsync(_page + 1, ct)) : Task.CompletedTask;

    public Task ChangePageSizeAsync(int index)
        => IsManagement && CurrentShop is not null && index >= 0 && index < PageSizes.Length && index != PageSizeIndex
            ? RunAsync(ct => LoadAsync(0, ct, pageSizeIndex: index))
            : Task.CompletedTask;

    [RelayCommand] private Task JumpToPageAsync() => RunAsync(async ct =>
    {
        if (!IsManagement || CurrentShop is null) return;
        if (_totalPages == 0)
        {
            JumpPageError = "当前没有可跳转的页面。";
            return;
        }
        if (!long.TryParse(JumpPage, out var page) || page < 1 || page > _totalPages || page - 1 > int.MaxValue)
        {
            JumpPageError = $"请输入 1 至 {_totalPages} 之间的整数页码。";
            return;
        }
        JumpPageError = "";
        await LoadAsync((int)(page - 1), ct);
    });

    public bool BeginReply(StoreProductReview review)
    {
        if (!IsManagement || CurrentShop is null || IsWorking || review.ReviewId == Guid.Empty) return false;
        _replyReviewId = review.ReviewId;
        ReplyDraft = review.Reply ?? "";
        Message = "";
        IsReplyEditorVisible = true;
        return true;
    }

    [RelayCommand] private void CancelReply() => IsReplyEditorVisible = false;

    [RelayCommand] private Task SaveReplyAsync() => RunAsync(async ct =>
    {
        if (!IsManagement || CurrentShop is null || !IsReplyEditorVisible) return;
        if (string.IsNullOrWhiteSpace(ReplyDraft))
        {
            Message = "请填写店铺回复。";
            return;
        }
        var saved = await service.SaveReviewReplyAsync(CurrentShop.Id, _replyReviewId, new(ReplyDraft), ct);
        ct.ThrowIfCancellationRequested();
        CancelReply();
        await UpdateReviewAsync(saved, ct);
        Message = "店铺回复已保存。";
    });

    public Task DeleteReplyAsync(StoreProductReview review) => RunAsync(async ct =>
    {
        if (!IsManagement || CurrentShop is null || !review.HasReply || review.ReviewId == Guid.Empty) return;
        if (!await dialogs.ShowConfirmationAsync("删除这条店铺回复？买家的评论和评分将保留。",
            "删除店铺回复", "删除", "取消")) return;
        ct.ThrowIfCancellationRequested();
        var updated = await service.DeleteReviewReplyAsync(CurrentShop.Id, review.ReviewId, ct);
        ct.ThrowIfCancellationRequested();
        if (_replyReviewId == review.ReviewId) CancelReply();
        await UpdateReviewAsync(updated, ct);
        Message = "店铺回复已删除。";
    });

    private async Task UpdateReviewAsync(StoreProductReview updated, CancellationToken ct)
    {
        if (_appliedReplied is { } replied && replied != updated.HasReply)
        {
            Items = Items.Where(item => item.ReviewId != updated.ReviewId).ToArray();
            await LoadAsync(_page, ct);
            if (Items.Length == 0 && HasPrevious) await LoadAsync(_page - 1, ct);
            return;
        }
        Items = Items.Select(item => item.ReviewId == updated.ReviewId ? updated : item).ToArray();
    }

    [RelayCommand] private Task SaveAsync() => RunAsync(async ct =>
    {
        if (!CanComment || IsManagement) return;
        int? rating = CanRate && ScoreIndex > 0 ? ScoreIndex : null;
        if (string.IsNullOrWhiteSpace(Comment) && rating is null)
        {
            Message = "请填写评论或选择评分。";
            return;
        }
        await service.SaveProductReviewAsync(_shopId, _productId, new(Comment, rating), ct);
        await LoadAsync(0, ct, fillForm: true);
        Message = "评价已保存。";
    });
}
