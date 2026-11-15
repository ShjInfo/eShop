using System.Collections.ObjectModel;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

// Shared by the profile entry and the result page, scoped to the current signed-in customer.
public partial class ShopApplicationStatusViewModel : ViewModelBase
{
    private readonly IShopApplicationService _service;
    private readonly IAppEnvironmentService _environment;
    private CancellationTokenSource _request;
    private long _version;
    private string _customerId;
    private bool _isGuest;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private bool _hasLoaded;
    [ObservableProperty] private string _message = "";
    public ObservableCollection<ShopApplicationSummary> Applications { get; } = new();
    public bool HasApplications => Applications.Count > 0;
    public string EntryTitle => HasApplications ? "我的申请" : "申请自己的店铺";
    public bool CanOperate => !IsWorking;
    public bool CanApplyAgain => !IsWorking && HasLoaded && Applications.All(x => x.Status == 3);
    public string ApplyButtonText => HasApplications ? "重新申请" : "申请自己的店铺";

    public ShopApplicationStatusViewModel(IShopApplicationService service, IAppEnvironmentService environment, INavigationService navigation)
        : base(navigation)
    {
        _service = service;
        _environment = environment;
        Applications.CollectionChanged += (_, _) => NotifyState();
    }

    partial void OnIsWorkingChanged(bool value) => NotifyState();
    partial void OnHasLoadedChanged(bool value) => NotifyState();
    private void NotifyState()
    {
        OnPropertyChanged(nameof(HasApplications));
        OnPropertyChanged(nameof(EntryTitle));
        OnPropertyChanged(nameof(CanOperate));
        OnPropertyChanged(nameof(CanApplyAgain));
        OnPropertyChanged(nameof(ApplyButtonText));
        OpenCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        ApplyAgainCommand.NotifyCanExecuteChanged();
    }

    public void ResetForUser(UserInfo user)
    {
        if (_customerId == user.UserId && _isGuest == user.IsGuestIdentity) return;
        Stop();
        SetUser(user);
    }

    private void SetUser(UserInfo user)
    {
        if (_customerId == user.UserId && _isGuest == user.IsGuestIdentity) return;
        _customerId = user.UserId;
        _isGuest = user.IsGuestIdentity;
        Applications.Clear();
        HasLoaded = false;
        Message = "";
    }

    public void Stop()
    {
        _version++;
        _request?.Cancel();
        IsWorking = false;
    }

    public void RecordSubmission(ShopApplicationSummary application)
    {
        if (_customerId != application.ApplicantSubject) return;
        Stop();
        var existing = Applications.FirstOrDefault(x => x.Id == application.Id);
        if (existing is null) Applications.Insert(0, application);
        else Applications[Applications.IndexOf(existing)] = application;
        HasLoaded = true;
        Message = "";
    }

    public override Task InitializeAsync() => RefreshAsync();

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task RefreshAsync()
    {
        var version = ++_version;
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        IsWorking = true;
        Message = "";
        try
        {
            var user = await _environment.IdentityService.GetUserInfoAsync();
            if (version != _version) return;
            SetUser(user);
            if (_isGuest || string.IsNullOrWhiteSpace(_customerId))
            {
                HasLoaded = true;
                return;
            }
            var applications = await _service.GetApplicationsAsync(false, request.Token);
            if (version != _version || request.IsCancellationRequested) return;
            Applications.Clear();
            foreach (var application in applications) Applications.Add(application);
            HasLoaded = true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (version == _version)
                Message = exception is HttpRequestException or TaskCanceledException
                    ? "申请状态暂时无法加载，请点击重试。" : exception.Message;
        }
        finally
        {
            if (version == _version) IsWorking = false;
            if (ReferenceEquals(_request, request)) _request = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private async Task OpenAsync()
    {
        if (!HasLoaded) await RefreshAsync();
        if (!HasLoaded) return;
        await NavigationService.NavigateToAsync(HasApplications ? "ShopApplicationResult" : "ShopApplication");
    }

    [RelayCommand(CanExecute = nameof(CanApplyAgain))]
    private Task ApplyAgainAsync() => NavigationService.NavigateToAsync("ShopApplication",
        new Dictionary<string, object> { ["returnToResults"] = true });
}
