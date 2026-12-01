using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Maui.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Feedback;
using eShop.ClientApp.Services.RequestProvider;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.ViewModels.Base;
using eShop.ClientApp.Views;
using Microsoft.Maui.Media;
using Microsoft.Maui.Storage;

namespace eShop.ClientApp.ViewModels;

public partial class ProfileViewModel : ViewModelBase
{
    private string _addressCustomerId;
    private const string SavedAvatarPathKey = "profile_avatar_path";
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly IRequestProvider _requestProvider;
    private readonly ISettingsService _settingsService;
    private readonly IMediaPicker _mediaPicker;
    private readonly IUserFeedbackService _feedbackService;
    private readonly Services.Shops.QuotaService _quota;
    private int _usageVersion;
    [ObservableProperty] private string _mapUsageHint = "";

    [ObservableProperty] private UserInfo _user = UserInfo.Default;
    [ObservableProperty] private string _avatarPath;
    [ObservableProperty] private string _editableUsername;
    [ObservableProperty] private string _editableNickname;
    [ObservableProperty] private string _editableEmail;
    [ObservableProperty] private string _editablePhoneNumber;
    [ObservableProperty] private string _addressName;
    [ObservableProperty] private string _recipientName;
    [ObservableProperty] private string _addressStreet;
    [ObservableProperty] private string _addressCity;
    [ObservableProperty] private string _addressState;
    [ObservableProperty] private string _addressZipCode;
    [ObservableProperty] private string _addressCountry;
    [ObservableProperty] private string _addressPhone;
    [ObservableProperty] private RegionOption _selectedCountry;
    [ObservableProperty] private RegionOption _selectedProvince;
    [ObservableProperty] private RegionOption _selectedCity;
    [ObservableProperty] private RegionOption _selectedCounty;
    [ObservableProperty] private AddressBookEntry _selectedAddress;
    [ObservableProperty] private bool _isShopManager;
    [ObservableProperty] private bool _isLoadingIdentity;
    [ObservableProperty] private bool _isSavingUsername;
    [ObservableProperty] private string _usernameMessage;
    [ObservableProperty] private bool _isSavingProfile;
    [ObservableProperty] private string _profileMessage;
    [ObservableProperty] private string _contactVerificationCode="";
    [ObservableProperty] private string _contactVerificationMessage="";
    [ObservableProperty] private bool _isVerifyingContact;
    private Guid _contactVerificationChallenge;

    [RelayCommand] private Task VerifyEmailAsync()=>SendContactVerificationAsync("email");
    [RelayCommand] private Task VerifyPhoneAsync()=>SendContactVerificationAsync("sms");
    private async Task SendContactVerificationAsync(string channel)
    {
        if(IsVerifyingContact)return;
        var editable=channel=="email"?EditableEmail:EditablePhoneNumber;
        var saved=channel=="email"?User.Email:User.PhoneNumber;
        if(string.IsNullOrWhiteSpace(saved)||!string.Equals(editable?.Trim(),saved?.Trim(),StringComparison.OrdinalIgnoreCase))
        {ContactVerificationMessage="请先保存当前邮箱或手机号，再发送验证。";return;}
        IsVerifyingContact=true;
        try
        {
            var result=await _appEnvironmentService.IdentityService.RequestBindingCodeAsync(channel);
            _contactVerificationChallenge=result.ChallengeId;ContactVerificationCode="";ContactVerificationMessage=result.Message;
        }
        catch(Exception ex){ContactVerificationMessage=ex is HttpRequestException or TaskCanceledException?"验证码服务暂不可用，请稍后重试。":ex.Message;}
        finally{IsVerifyingContact=false;}
    }

    [RelayCommand]
    private async Task ConfirmContactVerificationAsync()
    {
        if(IsVerifyingContact)return;
        if(_contactVerificationChallenge==Guid.Empty||string.IsNullOrWhiteSpace(ContactVerificationCode))
        {ContactVerificationMessage="请先发送并填写验证码。";return;}
        IsVerifyingContact=true;
        try
        {
            var result=await _appEnvironmentService.IdentityService.VerifyContactCodeAsync(new(_contactVerificationChallenge,ContactVerificationCode.Trim()),true);
            _contactVerificationChallenge=Guid.Empty;ContactVerificationCode="";ContactVerificationMessage=result.Message;
            await _appEnvironmentService.IdentityService.RefreshSessionAsync();
            User=UserInfo.UpdateModel(await _appEnvironmentService.IdentityService.GetUserInfoAsync());
        }
        catch(Exception ex){ContactVerificationMessage=ex is HttpRequestException or TaskCanceledException?"验证结果暂未确认，请稍后刷新个人资料。":ex.Message;}
        finally{IsVerifyingContact=false;}
    }
    [ObservableProperty] private string _currentPassword;
    [ObservableProperty] private string _newPassword;
    [ObservableProperty] private string _confirmPassword;
    [ObservableProperty] private bool _isChangePasswordVisible;
    [ObservableProperty] private bool _isPasswordVisible;
    public string DisplayPassword => IsPasswordVisible ? "密码已设置" : "********";
    public string PasswordRevealText => IsPasswordVisible ? "隐藏" : "显示";

    partial void OnIsPasswordVisibleChanged(bool value) { OnPropertyChanged(nameof(DisplayPassword)); OnPropertyChanged(nameof(PasswordRevealText)); }

    [RelayCommand]
    private void ShowPassword() => IsPasswordVisible = true;

    [RelayCommand]
    private void HidePassword() => IsPasswordVisible = false;

    [RelayCommand]
    private void TogglePasswordVisibility() => IsPasswordVisible = !IsPasswordVisible;

    [RelayCommand]
    private void ToggleChangePassword() => IsChangePasswordVisible = !IsChangePasswordVisible;
    [ObservableProperty] private string _passwordMessage;
    [ObservableProperty] private bool _isAddressEditorVisible;
    [ObservableProperty] private bool _isProvincePickerVisible;
    [ObservableProperty] private bool _isCityPickerVisible;
    [ObservableProperty] private AddressBookEntry _editingAddress;

    public ShopApplicationStatusViewModel ShopApplicationStatus { get; }

    public ProfileViewModel(IAppEnvironmentService appEnvironmentService, IRequestProvider requestProvider, ISettingsService settingsService, INavigationService navigationService, IMediaPicker mediaPicker, IUserFeedbackService feedbackService, ShopApplicationStatusViewModel shopApplicationStatus, Services.Shops.QuotaService quota = null) : base(navigationService)
    {
        ShopApplicationStatus = shopApplicationStatus;
        _quota = quota;
        ShopApplicationStatus.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ShopApplicationStatus.HasApplications)) OnPropertyChanged(nameof(CanApplyShop));
        };
        _appEnvironmentService = appEnvironmentService; _requestProvider = requestProvider; _settingsService = settingsService; _mediaPicker = mediaPicker; _feedbackService = feedbackService;
        WeakReferenceMessenger.Default.Register<ProfileViewModel, UserProfileUpdatedMessage>(this, (recipient, message) =>
        {
            recipient._usageVersion++;
            recipient.MapUsageHint = "";
            _ = MainThread.InvokeOnMainThreadAsync(async () =>
            {
            var current = await recipient._appEnvironmentService.IdentityService.GetUserInfoAsync();
            recipient.ShopApplicationStatus.ResetForUser(current);
            if (current.UserId == recipient._addressCustomerId) return;
            recipient.Addresses.Clear();
            recipient.SelectedAddress = null;
            recipient.EditingAddress = null;
            recipient.ClearAddressDraft();
            recipient._addressCustomerId = null;
            recipient.IsInitialized = false;
            });
        });
    }

    private readonly List<ChinaRegionNode> _chinaRegions = new();
    public ObservableCollection<AddressBookEntry> Addresses { get; } = new();
    public IReadOnlyList<RegionOption> CountryOptions { get; } = new[] { new RegionOption("中国", "CN"), new RegionOption("美国", "US"), new RegionOption("日本", "JP") };
    public IReadOnlyList<RegionOption> ProvinceOptions => SelectedCountry?.Code == "CN" ? _chinaRegions.Select(x => new RegionOption(x.Name, x.Code)).ToArray() : Array.Empty<RegionOption>();
    public IReadOnlyList<RegionOption> CityOptions => _chinaRegions.FirstOrDefault(x => x.Code == SelectedProvince?.Code)?.Children.Select(x => new RegionOption(x.Name, x.Code)).ToArray() ?? Array.Empty<RegionOption>();
    public IReadOnlyList<RegionOption> CountyOptions => _chinaRegions.SelectMany(x => x.Children).FirstOrDefault(x => x.Code == SelectedCity?.Code)?.Children.Select(x => new RegionOption(x.Name, x.Code)).ToArray() ?? Array.Empty<RegionOption>();    public string DisplayName => string.Join(" ", new[] { User.Name, User.LastName }.Where(x => !string.IsNullOrWhiteSpace(x))).Trim();
    public string AccountName => User.PreferredUsername ?? string.Empty;
    public string PlatformRole => IsLoadingIdentity || string.IsNullOrWhiteSpace(User.UserId) ? string.Empty : HasCommunityAppointment?eShop.Community.CommunityCaptainRole.SystemName:User.PlatformRole;
    public string AddressText => string.Join(", ", new[] { User.Street, User.Address, User.State, User.ZipCode, User.Country }.Where(x => !string.IsNullOrWhiteSpace(x)));
    public string MaskedCardNumber => string.IsNullOrWhiteSpace(User.CardNumber) ? string.Empty : User.CardNumber.Length <= 4 ? User.CardNumber : $"•••• •••• •••• {User.CardNumber[^4..]}";
    public bool CanApplyShop => !IsShopManager || ShopApplicationStatus.HasApplications;
    public bool IsPlatformAdmin => User.Roles.Any(role => role.Contains("Admin", StringComparison.OrdinalIgnoreCase));
    public string SelectedProvinceName => SelectedProvince?.Name ?? "请选择省";
    public string SelectedCityName => SelectedCity?.Name ?? "请选择市";

    public bool HasAvatar => !string.IsNullOrWhiteSpace(AvatarPath) && File.Exists(AvatarPath);

    partial void OnAvatarPathChanged(string value) => OnPropertyChanged(nameof(HasAvatar));

    private async Task LoadChinaRegionsAsync() { if (_chinaRegions.Count > 0) return; await using var stream = await FileSystem.OpenAppPackageFileAsync("Regions/china-level.json"); var regions = await JsonSerializer.DeserializeAsync<List<ChinaRegionNode>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); if (regions is not null) _chinaRegions.AddRange(regions); }

    public override async Task InitializeAsync()
    {
        await RefreshMapUsageAsync();
        var current = await _appEnvironmentService.IdentityService.GetUserInfoAsync();
        ShopApplicationStatus.ResetForUser(current);
        if (IsInitialized && _addressCustomerId == current.UserId)
        {
            await ShopApplicationStatus.InitializeAsync();
            return;
        }
        Addresses.Clear(); SelectedAddress = null; EditingAddress = null; ClearAddressDraft();
        _addressCustomerId = current.UserId;
        AvatarPath = Preferences.Get(SavedAvatarPathKey, string.Empty);
        IsLoadingIdentity = true;
        OnPropertyChanged(nameof(PlatformRole));
        await LoadChinaRegionsAsync();
        try
        {
            await _appEnvironmentService.IdentityService.RefreshSessionAsync();
            User = UserInfo.UpdateModel(await _appEnvironmentService.IdentityService.GetUserInfoAsync());
            var isAuthenticated = !User.IsGuestIdentity && !string.IsNullOrWhiteSpace(User.UserId);
            NavigationService.SetAuthenticationState(isAuthenticated);
            if (Shell.Current is AppShell shell)
            {
                var managementTab = Services.Navigation.ManagementNavigationPolicy.GetTab(User.Roles);
                shell.SetPlatformAdmin(isAuthenticated && managementTab == Services.Navigation.ManagementTab.Maintenance);
                if (isAuthenticated && managementTab == Services.Navigation.ManagementTab.Operations)
                    shell.SetShopAdmin(true);
                else if (!isAuthenticated || managementTab == Services.Navigation.ManagementTab.Maintenance || !shell.ShopStaffOnly)
                    shell.SetShopAdmin(false);
                var catalog = shell.Handler?.MauiContext?.Services.GetService(typeof(CatalogViewModel)) as CatalogViewModel;
                catalog?.SetAuthenticationState(isAuthenticated);
            }
            _addressCustomerId = User.UserId;
            if (string.IsNullOrWhiteSpace(User.UserId) && !User.IsGuestIdentity)
                User = UserInfo.UpdateModel(new UserInfo { IsGuest = true, Roles = new[] { "Guests" } });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Profile] Unable to load identity: {ex}");
            if (_appEnvironmentService.IdentityService.RequiresSignIn)
            {
                User = UserInfo.Default;
                NavigationService.SetAuthenticationState(false);
            }
        }
        var isGuest = User.IsGuestIdentity;
        // A guest has a role but no username. Keep the username field empty;
        // the role is rendered separately by PlatformRole.
        EditableUsername = User.PreferredUsername ?? string.Empty;
        EditableNickname = User.Name ?? string.Empty;
        EditableEmail = User.Email ?? string.Empty;
        EditablePhoneNumber = User.PhoneNumber ?? string.Empty;
        SelectedCountry = CountryOptions.FirstOrDefault(x => x.Name == User.Country) ?? CountryOptions[0];
        SelectedProvince = ProvinceOptions.FirstOrDefault(x => x.Name == User.State);
        SelectedCity = CityOptions.FirstOrDefault(x => x.Name == User.Address);
        IsShopManager = User.Roles.Any(eShop.ClientApp.Services.Navigation.ManagementNavigationPolicy.IsShopAdministrator);
        IsLoadingIdentity = false;
        OnPropertyChanged(nameof(DisplayName)); OnPropertyChanged(nameof(AccountName)); OnPropertyChanged(nameof(PlatformRole)); OnPropertyChanged(nameof(AddressText)); OnPropertyChanged(nameof(MaskedCardNumber)); OnPropertyChanged(nameof(CanApplyShop));
        await ShopApplicationStatus.InitializeAsync();
        // Orders are secondary profile data; do not block identity rendering on them.
        var orders = Array.Empty<eShop.ClientApp.Models.Orders.Order>();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            orders = (await _appEnvironmentService.OrderService.GetOrdersAsync().WaitAsync(timeout.Token)).ToArray();
        }
        catch { }
        Addresses.Clear();
        var token = await _appEnvironmentService.IdentityService.GetAuthTokenAsync();
        var addresses = await _requestProvider.GetAsync<List<AddressBookEntry>>($"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/api/identity/account/addresses", token);
        foreach (var address in addresses ?? []) { address.HasOrders = orders.Any(order => order.AddressId == address.Id); Addresses.Add(address); }
    }

    private async Task RefreshMapUsageAsync()
    {
        var version = ++_usageVersion;
        MapUsageHint = "";
        if (_quota is null) return;
        try
        {
            var identity = _appEnvironmentService.IdentityService;
            var customer = await identity.GetUserInfoAsync();
            if (customer.IsGuestIdentity || string.IsNullOrWhiteSpace(customer.UserId)) return;
            var hint = await _quota.LabelAsync("nearby");
            var latest = await identity.GetUserInfoAsync();
            if (version == _usageVersion && latest.UserId == customer.UserId && !latest.IsGuestIdentity)
                MapUsageHint = hint;
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine($"[Profile] Map usage unavailable: {error.GetType().Name}"); }
    }

    [RelayCommand]
    private async Task PickAvatarAsync()
    {
        try
        {
            var photos = await _mediaPicker.PickPhotosAsync(new MediaPickerOptions { Title = "选择头像", SelectionLimit = 1 });
            var photo = photos.FirstOrDefault();
            if (photo is null)
                return;

            var extension = Path.GetExtension(photo.FileName);
            if (string.IsNullOrWhiteSpace(extension) || extension.Length > 5)
                extension = ".jpg";

            var targetPath = Path.Combine(FileSystem.AppDataDirectory, $"profile-avatar{extension.ToLowerInvariant()}");
            var temporaryPath = targetPath + ".tmp";
            await using (var source = await photo.OpenReadAsync())
            await using (var destination = File.Create(temporaryPath))
            {
                await source.CopyToAsync(destination);
            }

            File.Move(temporaryPath, targetPath, true);
            var previousPath = AvatarPath;
            AvatarPath = targetPath;
            Preferences.Set(SavedAvatarPathKey, targetPath);

            if (!string.IsNullOrWhiteSpace(previousPath) &&
                !string.Equals(previousPath, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(previousPath); } catch { }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Profile] Unable to select avatar: {ex}");
        }
    }

    [RelayCommand] private void PickProvince() { IsCityPickerVisible = false; IsProvincePickerVisible = !IsProvincePickerVisible; }
    [RelayCommand] private void PickCity() { if (CityOptions.Count > 0) { IsProvincePickerVisible = false; IsCityPickerVisible = !IsCityPickerVisible; } }
    [RelayCommand] private void SelectProvince(RegionOption option) { SelectedProvince = option; IsProvincePickerVisible = false; }
    [RelayCommand] private void SelectCity(RegionOption option) { SelectedCity = option; IsCityPickerVisible = false; }

    partial void OnSelectedCountryChanged(RegionOption value) { SelectedProvince = null; SelectedCity = null; SelectedCounty = null; OnPropertyChanged(nameof(ProvinceOptions)); OnPropertyChanged(nameof(CityOptions)); OnPropertyChanged(nameof(CountyOptions)); OnPropertyChanged(nameof(SelectedProvinceName)); OnPropertyChanged(nameof(SelectedCityName)); }
    partial void OnSelectedProvinceChanged(RegionOption value) { SelectedCity = null; SelectedCounty = null; OnPropertyChanged(nameof(CityOptions)); OnPropertyChanged(nameof(CountyOptions)); OnPropertyChanged(nameof(SelectedProvinceName)); OnPropertyChanged(nameof(SelectedCityName)); }
    partial void OnSelectedCityChanged(RegionOption value) { SelectedCounty = null; OnPropertyChanged(nameof(CountyOptions)); }

    [RelayCommand] private void StartNewAddress() { EditingAddress = null; ClearAddressDraft(); IsAddressEditorVisible = true; }
    [RelayCommand] private void CancelAddressEdit() { EditingAddress = null; ClearAddressDraft(); IsAddressEditorVisible = false; }
    [RelayCommand]
    private async Task SaveUsernameAsync()
    {
        if (IsSavingUsername) return;
        if (string.IsNullOrWhiteSpace(EditableUsername))
        {
            UsernameMessage = _feedbackService.Publish(FeedbackLevel.Warning, "用户名", "用户名不能为空。").Message;
            return;
        }
        if (User.IsGuestIdentity)
        {
            UsernameMessage = _feedbackService.Publish(FeedbackLevel.Warning, "用户名", "请先登录后修改用户名。").Message;
            return;
        }
        IsSavingUsername = true;
        UsernameMessage = string.Empty;
        try
        {
            var token = await _appEnvironmentService.IdentityService.GetAuthTokenAsync();
            var endpoint = $"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/api/identity/account/username";
            var response = await _requestProvider.PostAsync<UpdateUsernameRequest, UpdateUsernameResponse>(endpoint, new UpdateUsernameRequest(EditableUsername.Trim()), token);
            await _appEnvironmentService.IdentityService.RefreshSessionAsync();
            User = UserInfo.UpdateModel(await _appEnvironmentService.IdentityService.GetUserInfoAsync());
            EditableUsername = User.PreferredUsername ?? string.Empty;
            OnPropertyChanged(nameof(DisplayName)); OnPropertyChanged(nameof(AccountName)); OnPropertyChanged(nameof(PlatformRole));
            WeakReferenceMessenger.Default.Send(new UserProfileUpdatedMessage());
            UsernameMessage = _feedbackService.Publish(FeedbackLevel.Success, "用户名", response?.Message ?? "用户名已更新").Message;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Profile] Save username failed: {ex}");
            UsernameMessage = _feedbackService.PublishException(ex, "用户名更新失败", "用户名更新失败，请检查网络后重试。").Message;
        }
        finally { IsSavingUsername = false; }
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        if (IsSavingProfile || string.IsNullOrWhiteSpace(EditableNickname))
        {
            ProfileMessage = _feedbackService.Publish(FeedbackLevel.Warning, "个人资料", "昵称不能为空。").Message;
            return;
        }

        IsSavingProfile = true;
        ProfileMessage = string.Empty;
        try
        {
            var token = await _appEnvironmentService.IdentityService.GetAuthTokenAsync();
            var endpoint = $"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/api/identity/account/profile";
            var response = await _requestProvider.PostAsync<UpdateProfileRequest, UpdateProfileResponse>(
                endpoint,
                new UpdateProfileRequest(EditableNickname.Trim(), EditableEmail?.Trim(), EditablePhoneNumber?.Trim()),
                token);

            await _appEnvironmentService.IdentityService.RefreshSessionAsync();
            User = UserInfo.UpdateModel(await _appEnvironmentService.IdentityService.GetUserInfoAsync());
            EditableNickname = User.Name ?? string.Empty;
            EditableEmail = User.Email ?? string.Empty;
            EditablePhoneNumber = User.PhoneNumber ?? string.Empty;
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(AccountName));
            OnPropertyChanged(nameof(PlatformRole));
            WeakReferenceMessenger.Default.Send(new UserProfileUpdatedMessage());
            ProfileMessage = _feedbackService.Publish(FeedbackLevel.Success, "个人资料", response?.Message ?? "个人资料已更新").Message;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Profile] Save profile failed: {ex}");
            ProfileMessage = _feedbackService.PublishException(ex, "个人资料更新失败", "个人资料更新失败，请检查网络后重试。").Message;
        }
        finally { IsSavingProfile = false; }
    }
    [RelayCommand] private async Task ChangePasswordAsync()
    {
        if (string.IsNullOrWhiteSpace(CurrentPassword) || string.IsNullOrWhiteSpace(NewPassword) || NewPassword != ConfirmPassword)
        {
            PasswordMessage = _feedbackService.Publish(FeedbackLevel.Warning, "密码修改", "请填写完整密码并确认两次输入一致。").Message;
            return;
        }
        try
        {
            var token = await _appEnvironmentService.IdentityService.GetAuthTokenAsync();
            var uri = $"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/api/identity/account/change-password";
            var result = await _requestProvider.PostAsync<ChangePasswordRequest, ChangePasswordResponse>(uri, new ChangePasswordRequest(CurrentPassword, NewPassword, ConfirmPassword), token);
            PasswordMessage = _feedbackService.Publish(result is null ? FeedbackLevel.Error : FeedbackLevel.Success, "密码修改", result?.Message ?? "密码修改失败").Message;
            if (result is not null) CurrentPassword = NewPassword = ConfirmPassword = string.Empty;
        }
        catch (Exception ex) { PasswordMessage = _feedbackService.PublishException(ex, "密码修改失败", "密码修改失败，请稍后重试。").Message; }
    }
    [RelayCommand] private async Task AddAddress()
    {
        if (string.IsNullOrWhiteSpace(AddressStreet)) return;
        if (EditingAddress is not null) { var changed = HasAddressChanged(EditingAddress); if (EditingAddress.HasOrders && changed) { var newName = !string.IsNullOrWhiteSpace(AddressName) && !string.Equals(AddressName.Trim(), EditingAddress.Name, StringComparison.OrdinalIgnoreCase) ? AddressName.Trim() : UniqueAddressName(EditingAddress.Name); Addresses.Add(CreateAddress(newName)); } else UpdateAddress(EditingAddress); EditingAddress = null; } else { Addresses.Add(CreateAddress(AddressName?.Trim())); }
        if (await SaveAddressesAsync()) { ClearAddressDraft(); IsAddressEditorVisible = false; }
    }
    [RelayCommand] private void EditAddress(AddressBookEntry address) { if (address is null) return; EditingAddress = address; IsAddressEditorVisible = true; AddressName = address.Name; RecipientName = address.RecipientName; AddressPhone = address.Phone; AddressStreet = address.Street; AddressCity = address.City; AddressState = address.State; AddressZipCode = address.ZipCode; AddressCountry = address.Country; SelectedCountry = CountryOptions.FirstOrDefault(x => x.Name == address.Country) ?? CountryOptions[0]; SelectedProvince = ProvinceOptions.FirstOrDefault(x => x.Name == address.State); SelectedCity = CityOptions.FirstOrDefault(x => x.Name == address.City); SelectedCounty = CountyOptions.FirstOrDefault(x => x.Name == address.County); }
    [RelayCommand] private async Task DeleteAddress(AddressBookEntry address) { if (address is null || address.HasOrders) return; Addresses.Remove(address); if (address.IsDefault && Addresses.Count > 0) Addresses[0].IsDefault = true; await SaveAddressesAsync(); }
    [RelayCommand] private async Task SetDefaultAddress(AddressBookEntry address) { if (address is null) return; foreach (var item in Addresses) item.IsDefault = item == address; await SaveAddressesAsync(); }
    private AddressBookEntry CreateAddress(string name) => new() { Name = name, RecipientName = RecipientName?.Trim(), Phone = AddressPhone?.Trim(), Street = AddressStreet.Trim(), City = SelectedCity?.Name ?? AddressCity?.Trim(), County = SelectedCounty?.Name, State = SelectedProvince?.Name ?? AddressState?.Trim(), ZipCode = AddressZipCode?.Trim(), Country = SelectedCountry?.Name ?? AddressCountry?.Trim(), IsDefault = Addresses.Count == 0 };
    private bool HasAddressChanged(AddressBookEntry address) => !string.Equals(address.Phone, AddressPhone?.Trim(), StringComparison.OrdinalIgnoreCase) || !string.Equals(address.Street, AddressStreet?.Trim(), StringComparison.OrdinalIgnoreCase) || !string.Equals(address.City, SelectedCity?.Name ?? AddressCity?.Trim(), StringComparison.OrdinalIgnoreCase) || !string.Equals(address.County, SelectedCounty?.Name, StringComparison.OrdinalIgnoreCase) || !string.Equals(address.State, SelectedProvince?.Name ?? AddressState?.Trim(), StringComparison.OrdinalIgnoreCase) || !string.Equals(address.ZipCode, AddressZipCode?.Trim(), StringComparison.OrdinalIgnoreCase) || !string.Equals(address.Country, SelectedCountry?.Name ?? AddressCountry?.Trim(), StringComparison.OrdinalIgnoreCase);
    private void UpdateAddress(AddressBookEntry address) { address.RecipientName = RecipientName?.Trim(); address.Phone = AddressPhone?.Trim(); address.Street = AddressStreet.Trim(); address.City = SelectedCity?.Name ?? AddressCity?.Trim(); address.County = SelectedCounty?.Name; address.State = SelectedProvince?.Name ?? AddressState?.Trim(); address.ZipCode = AddressZipCode?.Trim(); address.Country = SelectedCountry?.Name ?? AddressCountry?.Trim(); address.OnChanged(); }
    private string UniqueAddressName(string name) { var baseName = string.IsNullOrWhiteSpace(name) ? "地址" : name; var used = Addresses.Select(x => x.Name).Where(x => x is not null && x.StartsWith(baseName + "(", StringComparison.OrdinalIgnoreCase)).Select(x => int.TryParse(x[(baseName.Length + 1)..].TrimEnd(')'), out var n) ? n : 0).ToHashSet(); var number = 1; while (used.Contains(number)) number++; return $"{baseName}({number})"; }
    private async Task<bool> SaveAddressesAsync()
    {
        try
        {
        var user = await _appEnvironmentService.IdentityService.GetUserInfoAsync();
        if (user.UserId != _addressCustomerId) { Addresses.Clear(); throw new InvalidOperationException("客户已切换，请重新打开地址簿"); }
        var token = await _appEnvironmentService.IdentityService.GetAuthTokenAsync();
        await _requestProvider.PutAsync($"{_settingsService.IdentityEndpointBase.TrimEnd('/')}/api/identity/account/addresses", Addresses.ToList(), token);
        return true;
        }
        catch (Exception ex)
        {
            _feedbackService.PublishException(ex, "地址保存失败", "地址未保存，请确认当前客户后重试。");
            return false;
        }
    }
    private void ClearAddressDraft() { AddressName = RecipientName = AddressPhone = AddressStreet = AddressCity = AddressState = AddressZipCode = AddressCountry = string.Empty; }
    [RelayCommand] private Task ViewOrdersAsync() => NavigationService.NavigateToAsync("MyOrders");
    [RelayCommand] private Task ViewAddressOrdersAsync(AddressBookEntry address) => address is null || !address.HasOrders ? Task.CompletedTask : NavigationService.NavigateToAsync("MyOrders", new Dictionary<string, object> { ["Address"] = address.Id.ToString() });
    [RelayCommand] private Task ManageShopAsync() => NavigationService.NavigateToAsync("ShopWorkspace",new Dictionary<string,object>{{"manage",true}});
    [RelayCommand] private Task OpenGovernanceCommitteeAsync() => NavigationService.NavigateToAsync("GovernanceCommittee");
    [RelayCommand] private Task OpenGovernanceLedgerAsync() => NavigationService.NavigateToAsync("GovernanceLedger");
    [RelayCommand] private Task BrowseShopsAsync() => NavigationService.NavigateToAsync("ShopWorkspace",new Dictionary<string,object>{{"manage",false}});
    [RelayCommand] private Task StoreOrdersAsync()=>NavigationService.NavigateToAsync("StoreCheckout",new Dictionary<string,object>{{"section","orders"}});
    [RelayCommand] private Task ViewBasketAsync()=>Services.Basket.CustomerCartNavigation.OpenAsync(NavigationService);
    [RelayCommand] private Task ApplyShopAsync() => ShopApplicationStatus.OpenCommand.ExecuteAsync(null);
    [RelayCommand] private Task OpenSettingsAsync() => NavigationService.NavigateToAsync("Settings");
}

public sealed record RegionOption(string Name, string Code);
public sealed record UpdateUsernameRequest(string UserName);
public sealed record UpdateUsernameResponse(string UserId, string Message);
public sealed record UpdateProfileRequest(string Nickname, string Email, string PhoneNumber);
public sealed record UpdateProfileResponse(string UserId, string Message);

public sealed class ChinaRegionNode { public string Code { get; set; } public string Name { get; set; }
    public string RecipientName { get; set; } public string Province { get; set; } public List<ChinaRegionNode> Children { get; set; } = new(); }

public sealed class AddressBookEntry : ObservableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; }
    public string RecipientName { get; set; }
    public string Phone { get; set; }
    public string Street { get; set; }
    public string City { get; set; }
    public string County { get; set; }
    public string State { get; set; }
    public string ZipCode { get; set; }
    public string Country { get; set; }
    private bool _isDefault;
    private bool _hasOrders;
    public bool IsDefault { get => _isDefault; set => SetProperty(ref _isDefault, value); }
    public bool HasOrders { get => _hasOrders; set => SetProperty(ref _hasOrders, value); }
    public string Summary => string.Join(", ", new[] { RecipientName, Phone, Street, County, City, State, ZipCode, Country }.Where(x => !string.IsNullOrWhiteSpace(x)));
    public void OnChanged() { OnPropertyChanged(nameof(Name)); OnPropertyChanged(nameof(Summary)); }
}
