using System.Collections.ObjectModel;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class ShopApplicationViewModel(IShopApplicationService service, INavigationService navigation,
    ShopApplicationStatusViewModel applicationStatus) : ViewModelBase(navigation)
{
    private CancellationTokenSource _lifetime = new();
    private Guid _requestId = Guid.NewGuid();
    private bool _returnToResults;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _contactName = "";
    [ObservableProperty] private string _phone = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private ShopApplicationImage _logo;
    [ObservableProperty] private ShopApplicationImage _businessLicense;
    [ObservableProperty] private ShopApplicationImage _storefront;
    public string LogoFileName => Logo?.FileName ?? "未选择 Logo";
    public string LicenseFileName => BusinessLicense?.FileName ?? "未选择工商执照";
    public string StorefrontFileName => Storefront?.FileName ?? "未选择门面照";
    public ImageSource LogoPreview => Preview(Logo);
    public ImageSource LicensePreview => Preview(BusinessLicense);
    public ImageSource StorefrontPreview => Preview(Storefront);
    private static ImageSource Preview(ShopApplicationImage image) => image is null ? null : ImageSource.FromStream(() => new MemoryStream(image.Content,false));
    partial void OnLogoChanged(ShopApplicationImage value) { OnPropertyChanged(nameof(LogoFileName)); OnPropertyChanged(nameof(LogoPreview)); }
    partial void OnBusinessLicenseChanged(ShopApplicationImage value) { OnPropertyChanged(nameof(LicenseFileName)); OnPropertyChanged(nameof(LicensePreview)); }
    partial void OnStorefrontChanged(ShopApplicationImage value) { OnPropertyChanged(nameof(StorefrontFileName)); OnPropertyChanged(nameof(StorefrontPreview)); }
    [RelayCommand] private void RemoveImage(string kind)
    {
        if (!CanSubmit) return;
        switch (kind) { case "logo": Logo = null; break; case "license": BusinessLicense = null; break; case "storefront": Storefront = null; break; }
    }
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _submissionError = "";
    [ObservableProperty] private bool _submissionSaved;
    public string SubmitButtonText => IsWorking ? "正在处理，请稍候…" : "提交申请";
    [ObservableProperty] private string _location = "";
    [ObservableProperty] private double? _latitude;
    [ObservableProperty] private double? _longitude;
    [ObservableProperty] private ApplicationCategoryOption _selectedCategory;
    public string CategoryDisplayText => SelectedCategory?.Name ?? "选择店铺分类（可搜索）";
    partial void OnSelectedCategoryChanged(ApplicationCategoryOption value) => OnPropertyChanged(nameof(CategoryDisplayText));
    [ObservableProperty] private int _hostingIndex = -1;
    [ObservableProperty] private string _externalUrl="";
    public bool IsSelfHosted=>HostingIndex==1;
    partial void OnHostingIndexChanged(int value)=>OnPropertyChanged(nameof(IsSelfHosted));
    [ObservableProperty] private string _agreementName = "平台协议模板（待正式发布）";
    [ObservableProperty] private string _optionsMessage = "";
    private string _agreementVersion = "template-v1";
    [ObservableProperty] private string _agreementSignerName = "";
    [ObservableProperty] private bool _agreementConfirmed;
    [ObservableProperty] private byte[] _agreementSignature;
    [ObservableProperty] private ShopApplicationFile _signedAgreementFile;
    [ObservableProperty] private string _agreementSigningMessage = "";
    public string SignedAgreementFileName => SignedAgreementFile?.FileName ?? "未选择已签协议文件";
    public string SignatureStatus => AgreementSignature is null ? "尚未手写签名" : "签名已录入，可保存草稿或随申请提交";
    public ImageSource AgreementSignaturePreview => AgreementSignature is null ? null : ImageSource.FromStream(() => new MemoryStream(AgreementSignature,false));
    partial void OnSignedAgreementFileChanged(ShopApplicationFile value) { AgreementConfirmed = false; OnPropertyChanged(nameof(SignedAgreementFileName)); }
    partial void OnAgreementSignatureChanged(byte[] value) { AgreementConfirmed = false; OnPropertyChanged(nameof(SignatureStatus)); OnPropertyChanged(nameof(AgreementSignaturePreview)); }
    partial void OnAgreementSignerNameChanged(string value) => AgreementConfirmed = false;
    [RelayCommand] private void ClearAgreementSigning()
    {
        AgreementSignerName = ""; AgreementSignature = null; SignedAgreementFile = null; AgreementConfirmed = false;
    }
    public ShopAgreementSigning CreateAgreementSigning()
    {
        if (AgreementSignature is null && SignedAgreementFile is null && !AgreementConfirmed && string.IsNullOrWhiteSpace(AgreementSignerName)) return null;
        if (string.IsNullOrWhiteSpace(AgreementSignerName) || AgreementSignerName.Trim().Length > 200 || !AgreementConfirmed)
            throw new InvalidOperationException("请填写签署人姓名，并确认已阅读本版本协议。");
        if (AgreementSignature is null && SignedAgreementFile is null) throw new InvalidOperationException("请手写签名或上传已签署协议。");
        return new ShopAgreementSigning(AgreementSignerName.Trim(),true,AgreementSignature,SignedAgreementFile);
    }
    private bool _optionsLoaded;
    [ObservableProperty] private IReadOnlyList<ApplicationCategoryOption> _categories = Array.Empty<ApplicationCategoryOption>();
    public List<string> HostingOptions { get; } = ["平台服务器", "自有主机"];
    public string CoordinatesText => Latitude.HasValue ? $"已选坐标（WGS84）：{Latitude:F6}, {Longitude:F6}" : "尚未选点（提交前必选）";
    partial void OnLatitudeChanged(double? value) => OnPropertyChanged(nameof(CoordinatesText));
    partial void OnLongitudeChanged(double? value) => OnPropertyChanged(nameof(CoordinatesText));
    public string MapUrl => service.PublicUrl("shop-location.html") + (Latitude.HasValue ? FormattableString.Invariant($"?lat={Latitude}&lng={Longitude}") : "");
    public string AgreementUrl(bool download) => service.PublicUrl($"api/shop-agreement?version={Uri.EscapeDataString(_agreementVersion)}&download={download.ToString().ToLowerInvariant()}");
    [RelayCommand] private void ClearLocation() { Location = ""; Latitude = Longitude = null; }
    public async Task LoadOptionsAsync()
    {
        try
        {
            var options = await service.GetOptionsAsync(_lifetime.Token);
            _latestAgreementVersion=options.AgreementVersion; _latestAgreementName=options.AgreementName;
            var id = SelectedCategory?.Id;
            Categories = options.Categories.ToArray();
            SelectedCategory = Categories.FirstOrDefault(x => x.Id == id) ?? SelectedCategory;
            if (_preserveDraftAgreement && _agreementVersion != options.AgreementVersion)
            {
                HasNewerAgreement=true;
                AgreementSigningMessage="平台已有新版协议，已保留草稿中的原协议和签署资料。";
                _optionsLoaded=true;
                return;
            }
            if (_agreementVersion != options.AgreementVersion && (AgreementSignature is not null || SignedAgreementFile is not null || AgreementConfirmed))
            {
                ClearAgreementSigning();
                AgreementSigningMessage = "协议版本已更新，请查看新版协议后重新签署或上传。";
            }
            _agreementVersion = options.AgreementVersion; AgreementName = options.AgreementName;
            _optionsLoaded = true; OptionsMessage = Categories.Count == 0 ? "平台暂未发布可选店铺分类。" : "";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception) { OptionsMessage = "分类和协议加载失败，请刷新后重试。"; }
    }
    [ObservableProperty] private bool _isWorking;
    public ObservableCollection<ShopApplicationSummary> Applications { get; } = new();
    public bool CanOperate => !IsWorking;
    public bool CanSubmit => !IsWorking && !Applications.Any(x => x.Status is 0 or 1);

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _returnToResults = query.TryGetValue("returnToResults", out var value)
            && bool.TryParse(value?.ToString(), out var returnToResults) && returnToResults;
    }

    private Task ShowResultsAsync() => NavigationService.NavigateToAsync(_returnToResults ? ".." : "../ShopApplicationResult");

    partial void OnIsWorkingChanged(bool value) { OnPropertyChanged(nameof(SubmitButtonText)); NotifyActions(); }
    private void NotifyActions()
    {
        OnPropertyChanged(nameof(CanCheckNow));CheckNowCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSaveDraft));
        SaveDraftCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanOperate));
        OnPropertyChanged(nameof(CanSubmit));
        SubmitCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
    }

    public override async Task InitializeAsync()
    {
        if (_lifetime.IsCancellationRequested)
        {
            _lifetime.Dispose();
            _lifetime = new CancellationTokenSource();
        }
        await RefreshAsync();
        if(_draftLoaded&&!_lifetime.IsCancellationRequested)ScheduleAutomaticCheck();
        if (Applications.Any(x => x.Status is 0 or 1)) await ShowResultsAsync();
    }

    public void Stop() { _lifetime.Cancel(); StopAutomaticCheck(); }

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private Task RefreshAsync() => RunAsync(async ct =>
    {
        await LoadOptionsAsync();
        var applications = await service.GetApplicationsAsync(false, ct);
        Applications.Clear();
        foreach (var application in applications) Applications.Add(application);
        await LoadDraftOnceAsync(ct);
        // Recover a submission whose response was lost without using a new idempotency key.
        if (applications.Any(x => x.Id == _requestId)) _requestId = Guid.NewGuid();
        NotifyActions();
    });

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private Task SubmitAsync() => RunAsync(async ct =>
    {
        if (Latitude is not double latitude || Longitude is not double longitude ||
            !double.IsFinite(latitude) || !double.IsFinite(longitude) ||
            Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180 || (latitude == 0 && longitude == 0))
        {
            SubmissionError = Message = "请先在地图上选择有效的店铺位置，不能使用 (0,0)。";
            return;
        }
        await ValidateBeforeSubmitAsync(ct);
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(ContactName) || string.IsNullOrWhiteSpace(Phone))
            throw new InvalidOperationException("请填写店铺名称、联系人和联系电话。");
        if (Name.Trim().Length > 400 || ContactName.Trim().Length > 200 || Phone.Trim().Length > 50 || Description.Length > 4000)
            throw new InvalidOperationException("申请资料超过长度限制，请缩短后提交。");
        if (!_optionsLoaded) await LoadOptionsAsync();
        if (!_optionsLoaded) throw new InvalidOperationException("请先成功加载店铺分类和平台协议后再提交。");
        if (Location.Length > 500) throw new InvalidOperationException("店铺位置最多 500 字。");
        if (HostingIndex is not (0 or 1)) throw new InvalidOperationException("请选择服务器承载方式。");
        var result = await service.SubmitApplicationAsync(new SubmitShopApplicationRequest(_requestId,
            Name.Trim(), ContactName.Trim(), Phone.Trim(), Description.Trim(), SelectedCategory?.Id, Location.Trim(), Latitude, Longitude, HostingIndex == 1 ? "self" : "platform", _agreementVersion, Logo, BusinessLicense, Storefront, CreateAgreementSigning(), _draftRevision, HostingIndex==1?ExternalUrl.Trim():null), ct);
        SubmissionSaved = true;
        if (!Applications.Any(x => x.Id == result.Id)) Applications.Insert(0, result);
        _requestId = Guid.NewGuid();
        applicationStatus.RecordSubmission(result);
        Message = "申请已提交，请等待平台审核。可以刷新查看审核和店铺开通状态。";
        NotifyActions();
        await ShowResultsAsync();
    }, isSubmission: true);

    private async Task RunAsync(Func<CancellationToken, Task> action, bool isSubmission = false)
    {
        if (IsWorking) return;
        if (isSubmission) { SubmissionError = ""; SubmissionSaved = false; }
        if (_lifetime.IsCancellationRequested)
        {
            if (isSubmission) SubmissionError = Message = "申请页面会话已结束，请返回“我的”重新打开后再提交。";
            return;
        }
        IsWorking = true;
        Message = "";
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if(exception is ShopApplicationValidationException validation) ApplyAutomaticCheck(new(validation.Issues));
            Message = exception is HttpRequestException or TaskCanceledException
                ? "网络异常，请先刷新申请状态确认结果。再次提交会沿用本次申请标识。" : exception.Message;
            if (isSubmission)
            {
                if (SubmissionSaved) Message = "申请已保存，但申请结果页未能打开。请返回“我的”查看“我的申请”，无需重复提交。";
                SubmissionError = Message;
            }
        }
        finally { IsWorking = false; }
    }
}
