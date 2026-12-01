using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.ViewModels;

public partial class CatalogItemViewModel
{
    private readonly ShopRegistrationService _reviewService;
    private CancellationTokenSource _reviewCancellation;
    private CustomerContext.Scope _reviewScope;
    private int _reviewVersion;
    private int _reviewPage;
    private int _reviewShop;
    private int _reviewProduct;
    public string[] ReviewScores { get; } = ["暂不评分", "★ 1 分", "★★ 2 分", "★★★ 3 分", "★★★★ 4 分", "★★★★★ 5 分"];
    public bool ShowProductReviews => IsShopProduct && !IsBundle;
    public bool ShowProductRatingSummary => !ShowProductReviews || AllowsProductRatings;
    private eShop.ProductDisplay.ProductDisplayState DetailRatingState
    {
        get{
            var input=CatalogItem?.DisplayInput??new eShop.ProductDisplay.ProductDisplayInput(0);
            if(ShowProductReviews)input=input with{AllowsRatings=AllowsProductRatings};
            return eShop.ProductDisplay.ProductDisplayPresenter.Present(input,DateTimeOffset.UtcNow);
        }
    }
    public string DetailLitRatingStars=>new('★',DetailRatingState.RatingStars);
    public string DetailUnlitRatingStars=>new('★',5-DetailRatingState.RatingStars);
    public string DetailRatingDescription=>DetailRatingState.RatingDescription;
    private void RefreshDetailRating()
    {
        OnPropertyChanged(nameof(ShowProductRatingSummary));OnPropertyChanged(nameof(DetailLitRatingStars));
        OnPropertyChanged(nameof(DetailUnlitRatingStars));OnPropertyChanged(nameof(DetailRatingDescription));
    }
    [ObservableProperty] private StoreProductReview[] _productReviews = [];
    [ObservableProperty] private bool _allowsProductComments;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowProductRatingSummary)),
        NotifyPropertyChangedFor(nameof(DetailLitRatingStars)),NotifyPropertyChangedFor(nameof(DetailUnlitRatingStars)),
        NotifyPropertyChangedFor(nameof(DetailRatingDescription))] private bool _allowsProductRatings;
    [ObservableProperty] private bool _canWriteProductReview;
    [ObservableProperty] private bool _reviewsBusy;
    [ObservableProperty] private bool _hasPreviousReviews;
    [ObservableProperty] private bool _hasNextReviews;
    [ObservableProperty] private string _reviewStatus = "";
    [ObservableProperty] private string _reviewComment = "";
    [ObservableProperty] private int _reviewScoreIndex;
    [ObservableProperty] private string _reviewCountText = "";

    private void ResetReviewsForCustomer()
    {
        if(_reviewScope==_customers?.Current.Scope)return;
        _reviewCancellation?.Cancel();++_reviewVersion;
        ProductReviews=[];ReviewComment="";ReviewScoreIndex=0;CanWriteProductReview=false;ReviewStatus="";
        ReviewsBusy=false;
        if(_observing)_=LoadReviewsAsync(0,true);
    }
    private bool IsReviewCurrent(int version,CustomerContext.Scope scope,int shop,int product)
        =>_observing&&version==_reviewVersion&&_customers?.Current.Scope==scope&&CatalogItem?.ShopId==shop&&CatalogItem?.Id==product;

    public async Task LoadReviewsAsync(int page=0,bool fillForm=false)
    {
        OnPropertyChanged(nameof(ShowProductReviews));
        if(!ShowProductReviews||_reviewService is null)return;
        _reviewCancellation?.Cancel();_reviewCancellation?.Dispose();_reviewCancellation=new();
        var ct=_reviewCancellation.Token;var version=++_reviewVersion;
        var scope=_customers?.Current.Scope;
        var shop=CatalogItem.ShopId;var product=CatalogItem.Id;
        if(_reviewScope!=scope||_reviewShop!=shop||_reviewProduct!=product){
            ProductReviews=[];ReviewComment="";ReviewScoreIndex=0;CanWriteProductReview=false;
            AllowsProductComments=AllowsProductRatings=false;ReviewCountText="";
        }
        _reviewScope=scope;_reviewShop=shop;_reviewProduct=product;
        ReviewsBusy=true;ReviewStatus="";
        try
        {
            var result=scope?.IsAuthenticated==true
                ?await _reviewService.GetProductReviewsAsync(shop,product,page,ct)
                :await _reviewService.GetPublicProductReviewsAsync(shop,product,page,ct);
            if(!IsReviewCurrent(version,scope,shop,product))return;
            ProductReviews=result.Items;
            AllowsProductComments=result.AllowsComments;AllowsProductRatings=result.AllowsRatings;
            CanWriteProductReview=result.AllowsComments&&scope?.IsAuthenticated==true;
            _reviewPage=result.PageIndex??page;HasPreviousReviews=_reviewPage>0;HasNextReviews=result.HasNext;
            ReviewCountText=$"共 {result.TotalCount} 条评价";
            if(fillForm){ReviewComment=result.OwnReview?.Comment??"";ReviewScoreIndex=result.OwnReview?.Rating??0;}
            ReviewStatus=!result.AllowsComments?"店主暂未开放评论。":scope?.IsAuthenticated!=true?"登录后可评论和评分。":"每个账号对本商品保留一条评价，可再次编辑保存。";
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception e)when(e is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or TaskCanceledException)
        {if(IsReviewCurrent(version,scope,shop,product))ReviewStatus=e is InvalidOperationException?e.Message:"商品评价暂时无法读取，请点击刷新重试。";}
        finally{if(version==_reviewVersion)ReviewsBusy=false;}
    }
    [RelayCommand] private Task RefreshReviewsAsync()=>ReviewsBusy?Task.CompletedTask:LoadReviewsAsync(_reviewPage);
    [RelayCommand] private Task PreviousReviewsAsync()=>ReviewsBusy||!HasPreviousReviews?Task.CompletedTask:LoadReviewsAsync(_reviewPage-1);
    [RelayCommand] private Task NextReviewsAsync()=>ReviewsBusy||!HasNextReviews?Task.CompletedTask:LoadReviewsAsync(_reviewPage+1);
    [RelayCommand] private async Task SaveProductReviewAsync()
    {
        if(ReviewsBusy||!CanWriteProductReview||_reviewService is null)return;
        var scope=_customers?.Current.Scope;var shop=CatalogItem.ShopId;var product=CatalogItem.Id;var version=_reviewVersion;
        if(scope?.IsAuthenticated!=true||scope!=_reviewScope){ResetReviewsForCustomer();return;}
        int? rating=AllowsProductRatings&&ReviewScoreIndex>0?ReviewScoreIndex:null;
        if(string.IsNullOrWhiteSpace(ReviewComment)&&rating is null){ReviewStatus=AllowsProductRatings?"请填写评论或选择评分。":"请填写评论。";return;}
        ReviewsBusy=true;
        try
        {
            await _reviewService.SaveProductReviewAsync(shop,product,new(ReviewComment,rating),_reviewCancellation.Token);
            if(!IsReviewCurrent(version,scope,shop,product))return;
            await LoadReviewsAsync(0,true);
            if(_customers?.Current.Scope==scope&&_observing)ReviewStatus="评价已保存。";
        }
        catch(OperationCanceledException){}
        catch(Exception e)when(e is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException)
        {if(IsReviewCurrent(version,scope,shop,product))ReviewStatus=e is InvalidOperationException?e.Message:"评价结果尚未确认，请先刷新核对；输入已保留。";}
        finally{if(_customers?.Current.Scope==scope&&_observing)ReviewsBusy=false;}
    }
}
