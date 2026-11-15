using System.Collections.ObjectModel;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class ShopApplicationReviewViewModel : ShopRegistrationViewModel
{
    private readonly IShopRegistrationService _initializationService;
    private readonly IDialogService _dialogs;
    private readonly IShopReviewOptionsService _reviewOptions;
    public ShopReviewOptions ReviewOptions {get;private set;}=new([],[]);
    public bool IsReferencePickerOpen {get;private set;}
    private bool _skipReferenceReturnInitialization;
    public void OpenReferencePicker(){IsReferencePickerOpen=true;_skipReferenceReturnInitialization=true;}
    public void CloseReferencePicker(){IsReferencePickerOpen=false;}
    public string CategoryDisplayText=>ReferenceName(ReviewOptions.Categories,ShopCategoryId,"请选择店铺分类");
    public string StorageDisplayText=>ReferenceName(ReviewOptions.Storages,StorageId,"请选择仓储");
    private static string ReferenceName(List<ApplicationCategoryOption> options,string id,string empty)
        =>options.FirstOrDefault(x=>x.Id.ToString()==id)?.Name??(string.IsNullOrEmpty(id)?empty:"原选择已不可用，请重新选择");
    public void SelectReference(string kind,ApplicationCategoryOption option)
    {
        var id=option?.Id.ToString()??"";
        if(kind=="category")ShopCategoryId=id;
        else if(kind=="storage")StorageId=id;
        NotifyReferenceNames();
    }
    private void NotifyReferenceNames()
    {
        OnPropertyChanged(nameof(CategoryDisplayText));OnPropertyChanged(nameof(StorageDisplayText));
    }
    private void ValidateReviewReferences()
    {
        if(!ReviewOptions.Categories.Any(x=>x.Id.ToString()==ShopCategoryId))throw new InvalidOperationException("请选择有效的店铺分类。");
        if(SelectedApplication.CategoryId.HasValue&&SelectedApplication.CategoryId.Value.ToString()!=ShopCategoryId)
            throw new InvalidOperationException("店铺分类须与申请分类一致，请选择申请中的分类。");
        if(!ReviewOptions.Storages.Any(x=>x.Id.ToString()==StorageId))throw new InvalidOperationException("请选择有效的仓储。");
    }
    private readonly IShopApplicationService _applications;
    private readonly IShopApplicationLocationService _locations;
    private ShopApplicationSummary _locationBase;
    private Guid _locationOperation=Guid.NewGuid();
    private bool _updatingLocation;
    private bool _isLocationMapOpen;
    private bool _skipMapReturnInitialization;
    public bool IsReviewMessageOpen {get;private set;}
    public bool CanWriteReviewMessage=>!IsWorking&&SelectedApplication is not null;
    [RelayCommand(CanExecute=nameof(CanWriteReviewMessage))]
    private Task WriteReviewMessageAsync()=>RunAsync(async ct=>
    {
        var application=SelectedApplication;if(application is null)return;
        try
        {
            var issues=_locations is null?null:await _locations.GetApplicationReviewIssuesAsync(application.Id,ct);
            ct.ThrowIfCancellationRequested();
            var blocks=new List<string>();
            if(!string.IsNullOrWhiteSpace(ReviewNote))blocks.Add("审核问题："+ReviewNote.Trim());
            blocks.AddRange(issues?.LocationIssues??[]);
            if(!string.IsNullOrWhiteSpace(LocationChangeReason))blocks.Add("待确认的位置说明："+LocationChangeReason.Trim());
            var text=$"关于您的店铺申请“{application.Name}”，本次审核问题汇总如下：\n\n"+string.Join("\n\n",blocks.Distinct());
            IsReviewMessageOpen=true;
            await NavigationService.NavigateToAsync("Notifications",new Dictionary<string,object>{{"reviewMessageContext",
                new ReviewMessageContext(application.Id,application.Name,application.ApplicantUserName??"",text,issues?.SentMessageId,blocks.Distinct().ToArray())}});
        }
        catch(Exception ex){IsReviewMessageOpen=false;ErrorMessage="审核私信打开失败："+ex.Message;}
    });
    public bool IsLocationMapOpen {get=>_isLocationMapOpen;set{_isLocationMapOpen=value;if(value)_skipMapReturnInitialization=true;}}
    [ObservableProperty] private string _locationText="";
    [ObservableProperty] private double? _locationLatitude;
    [ObservableProperty] private double? _locationLongitude;
    [ObservableProperty] private string _locationChangeReason="";
    public bool CanViewLocation=>!IsWorking&&SelectedApplication is not null;
    public bool CanEditLocation=>CanViewLocation&&SelectedApplication.Status==0;
    public string LocationCoordinatesText=>LocationLatitude.HasValue&&LocationLongitude.HasValue?FormattableString.Invariant($"坐标（WGS84）：{LocationLatitude:F6}, {LocationLongitude:F6}"):"坐标（WGS84）：尚未选点";
    public string LocationMapUrl=>_applications.PublicUrl("shop-location.html")+(LocationLatitude.HasValue&&LocationLongitude.HasValue?FormattableString.Invariant($"?lat={LocationLatitude}&lng={LocationLongitude}"):"");
    private void LocationEdited(){if(!IsWorking)_locationOperation=Guid.NewGuid();OnPropertyChanged(nameof(LocationCoordinatesText));}
    partial void OnLocationTextChanged(string value)=>LocationEdited();
    partial void OnLocationLatitudeChanged(double? value)=>LocationEdited();
    partial void OnLocationLongitudeChanged(double? value)=>LocationEdited();
    partial void OnLocationChangeReasonChanged(string value)=>LocationEdited();
    private Guid? _requestedApplicationId;
    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        base.ApplyQueryAttributes(query);
        _requestedApplicationId = query.TryGetValue("applicationId", out var value) && Guid.TryParse(value?.ToString(), out var id) ? id : null;
    }
    [ObservableProperty] private ShopApplicationSummary _selectedApplication;
    [ObservableProperty] private string _reviewNote = "";
    public ObservableCollection<ShopApplicationSummary> Applications { get; } = new();
    public bool CanApprove => !IsWorking && SelectedApplication?.Status is 0 or 1;
    public bool CanReject => !IsWorking && SelectedApplication?.Status == 0;
    public bool CanContinue => !IsWorking && SelectedApplication?.CanContinue == true;
    public bool CanEditReview => !IsWorking && SelectedApplication?.Status == 0;
    public string InitializationButtonText=>SelectedApplication?.DatabaseProvisioningStatus is 0 or 3
        ?"初始化店铺装修包":"查看初始化状态";
    public string ApproveButtonText => SelectedApplication?.Status == 1 ? "继续授权（沿用已注册店铺）" : "审核通过并注册店铺";

    public ShopApplicationReviewViewModel(IShopApplicationService applications, IShopRegistrationService shops, INavigationService navigation,IShopApplicationLocationService locations=null,IShopReviewOptionsService reviewOptions=null,IDialogService dialogs=null)
        : base(shops, navigation) { _initializationService=shops;_dialogs=dialogs;_applications = applications;_locations=locations;_reviewOptions=reviewOptions??applications as IShopReviewOptionsService; }

    partial void OnSelectedApplicationChanged(ShopApplicationSummary value)
    {
        if(_updatingLocation){NotifyActions();return;}
        _locationBase=value;LocationText=value?.Location??"";LocationLatitude=value?.Latitude;LocationLongitude=value?.Longitude;LocationChangeReason="";
        Name = value?.Name ?? "";
        OwnerGlobalPersonId = value?.OwnerGlobalPersonId?.ToString() ?? "";
        ShortDescription = value?.Description ?? "";
        FullDescription = "";
        ReviewNote = value?.ReviewNote ?? "";
        StorageId = AddressId = Url = SecureUrl = Hosts = "";
        ShopCategoryId = value?.CategoryId?.ToString() ?? "";
        if(ReviewOptions.Storages.Count==1)StorageId=ReviewOptions.Storages[0].Id.ToString();
        NotifyReferenceNames();
        SslEnabled = false;
        OnPropertyChanged(nameof(InitializationButtonText));
        OnPropertyChanged(nameof(ApproveButtonText));
        NotifyActions();
    }

    protected override void NotifyActions()
    {
        base.NotifyActions();
        OnPropertyChanged(nameof(CanApprove));
        OnPropertyChanged(nameof(CanReject));
        OnPropertyChanged(nameof(CanContinue));
        OnPropertyChanged(nameof(CanEditReview));
        OnPropertyChanged(nameof(CanWriteReviewMessage));WriteReviewMessageCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanViewLocation));
        OnPropertyChanged(nameof(CanEditLocation));
        SaveLocationCommand.NotifyCanExecuteChanged();
        ApproveCommand.NotifyCanExecuteChanged();
        RejectCommand.NotifyCanExecuteChanged();
        ContinueCommand.NotifyCanExecuteChanged();
        ReloadApplicationsCommand.NotifyCanExecuteChanged();
    }

    public override async Task InitializeAsync()
    {
        if(IsReferencePickerOpen||_skipReferenceReturnInitialization){_skipReferenceReturnInitialization=false;return;}
        if(IsReviewMessageOpen){IsReviewMessageOpen=false;return;}
        if(IsLocationMapOpen||_skipMapReturnInitialization){_skipMapReturnInitialization=false;return;}
        ResetLifetime();
        await ReloadApplicationsAsync();
    }

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private Task ReloadApplicationsAsync() => RunAsync(LoadAsync);

    private async Task LoadAsync(CancellationToken ct)
    {
        var selectedId = _requestedApplicationId ?? SelectedApplication?.Id;
        ReviewOptions=_reviewOptions is null?new([],[]):await _reviewOptions.GetShopReviewOptionsAsync(ct);
        var rows = await _applications.GetApplicationsAsync(true, ct);
        Applications.Clear();
        foreach (var row in rows) Applications.Add(row);
        SelectedApplication = Applications.FirstOrDefault(x => x.Id == selectedId);
        if (_requestedApplicationId.HasValue && SelectedApplication is null)
            throw new InvalidOperationException("该店铺申请已不存在，请返回店铺管理刷新列表。");
        _requestedApplicationId = null;
    }

    [RelayCommand(CanExecute=nameof(CanEditLocation))]
    private Task SaveLocationAsync()=>RunAsync(async ct=>
    {
        if(_locations is null)throw new InvalidOperationException("位置修改服务尚未配置。");
        if(LocationLatitude is not {} lat||LocationLongitude is not {} lng||!double.IsFinite(lat)||!double.IsFinite(lng)||Math.Abs(lat)>90||Math.Abs(lng)>180)
            throw new InvalidOperationException("请在地图上选择有效位置。");
        if(string.IsNullOrWhiteSpace(LocationChangeReason)||LocationChangeReason.Trim().Length>2000)throw new InvalidOperationException("请填写位置修改说明（1 至 2000 字），该说明将归入审核问题汇总。");
        if(LocationText.Trim().Length>500)throw new InvalidOperationException("位置文字最多 500 字。");
        var original=_locationBase;
        if(original.Location==LocationText.Trim()&&original.Latitude==lat&&original.Longitude==lng){Message="位置未变化，无需保存或发送通知。";return;}
        var result=await _locations.ChangeApplicationLocationAsync(original.Id,new(_locationOperation,LocationText.Trim(),lat,lng,LocationChangeReason.Trim(),original.Location,original.Latitude,original.Longitude),ct);
        result=result with{ApplicantUserName=original.ApplicantUserName};
        _updatingLocation=true;
        try{Applications[Applications.IndexOf(SelectedApplication)]=result;SelectedApplication=result;}
        finally{_updatingLocation=false;}
        _locationBase=result;LocationText=result.Location;LocationLatitude=result.Latitude;LocationLongitude=result.Longitude;LocationChangeReason="";_locationOperation=Guid.NewGuid();
        Message="位置已保存，修改说明已归入本次审核问题；请点击“汇总审核问题 / 写私信”，确认后统一发送一封私信。";
    });

    [RelayCommand(CanExecute = nameof(CanApprove))]
    private Task ApproveAsync() => ReviewAsync(true);
    [RelayCommand(CanExecute = nameof(CanReject))]
    private Task RejectAsync() => ReviewAsync(false);

    private Task ReviewAsync(bool approve) => RunAsync(async ct =>
    {
        if (!approve && string.IsNullOrWhiteSpace(ReviewNote)) throw new InvalidOperationException("请填写拒绝原因。");
        if(approve&&_locationBase is {} source&&(source.Location!=LocationText.Trim()||source.Latitude!=LocationLatitude||source.Longitude!=LocationLongitude))
            throw new InvalidOperationException("位置调整尚未保存，请先填写修改说明并保存位置，再继续审核。");
        var selected = SelectedApplication;
        if(approve&&selected.Status==0)ValidateReviewReferences();
        var shop = approve && selected.Status == 0 ? CreateRegistrationRequest(requireOwner:false,requireAddress:false,requireUrl:false) : null;
        try
        {
            var result = await _applications.ReviewApplicationAsync(selected.Id, new ReviewShopApplicationRequest(shop, ReviewNote), approve, ct);
            Applications[Applications.IndexOf(selected)] = result;
            SelectedApplication = result;
            Message = approve ? (result.HostingMode=="self"?"审核与店主授权完成。店主可在“我的申请”下载装修安装包，在本机安装并接入平台代理。":"审核与店主授权完成。"+ShopInitialization.DeferredMessage) : "申请已拒绝，申请人可查看原因后重新申请。";
        }
        catch
        {
            // Refresh even when the response failed: registration may already have committed.
            try { await LoadAsync(ct); } catch (Exception) { }
            throw;
        }
        if(approve&&SelectedApplication?.CanContinue==true&&SelectedApplication.DatabaseProvisioningStatus is 0 or 3&&_dialogs is not null)
            await InitializeSelectedShopAsync(ct);
    });

    private async Task InitializeSelectedShopAsync(CancellationToken ct)
    {
        var application=SelectedApplication;
        if(_dialogs is null)throw new InvalidOperationException("初始化确认服务尚未配置。");
        var result=await ShopInitialization.ConfirmAndStartAsync(application.ShopId.Value,application.Name,_initializationService,_dialogs,ct);
        if(result is null){Message=ShopInitialization.DeferredMessage;return;}
        var updated=application with{DatabaseProvisioningStatus=result.DatabaseProvisioningStatus,DatabaseName=result.DatabaseName};
        Applications[Applications.IndexOf(application)]=updated;
        SelectedApplication=updated;
        Message=result.DatabaseProvisioningStatus==1?"店铺装修包初始化已启动，请稍后刷新查看结果。":result.StatusText;
    }

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private Task ContinueAsync()
    {
        if(SelectedApplication.DatabaseProvisioningStatus is 0 or 3)return RunAsync(InitializeSelectedShopAsync);
        return NavigationService.NavigateToAsync("ShopRegistration",
            new Dictionary<string, object> { ["shopId"] = SelectedApplication.ShopId.Value });
    }
}
