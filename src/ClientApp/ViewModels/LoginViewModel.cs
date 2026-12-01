using System.Diagnostics;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Navigation;
using eShop.ClientApp.Services.OpenUrl;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Validations;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class LoginViewModel : ViewModelBase
{
    public void ClearAuthenticationDraft()
    {
        if (IsBusy) throw new InvalidOperationException("认证请求正在处理，请稍后再取消。");
        Password.Value = ""; ResetCode = RecoveryPassword = RecoveryConfirmPassword = ContactRecoveryCode = "";
        RecoveryContact = ""; _recoveryChallenge = Guid.Empty; IsContactRecovery = IsPasswordRecovery = false; Message = "";
    }
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly IOpenUrlService _openUrlService;
    private readonly ISettingsService _settingsService;

    [ObservableProperty] private bool _isLogin;
    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty,NotifyPropertyChangedFor(nameof(IsRecoveringPassword))] private bool _isPasswordRecovery;
    [ObservableProperty,NotifyPropertyChangedFor(nameof(IsRecoveringPassword))] private bool _isContactRecovery;
    [ObservableProperty] private int _recoveryChannelIndex;
    [ObservableProperty] private string _recoveryContact="";
    [ObservableProperty] private string _contactRecoveryCode="";
    private Guid _recoveryChallenge;
    public bool IsRecoveringPassword=>IsPasswordRecovery||IsContactRecovery;
    public IReadOnlyList<string> RecoveryChannels{get;}=["邮箱","手机号"];
    partial void OnRecoveryContactChanged(string value){_recoveryChallenge=Guid.Empty;ContactRecoveryCode="";}
    partial void OnRecoveryChannelIndexChanged(int value){RecoveryContact="";_recoveryChallenge=Guid.Empty;ContactRecoveryCode="";}

    [RelayCommand]
    private void ToggleContactRecovery()
    {
        IsContactRecovery=!IsContactRecovery;IsPasswordRecovery=false;
        RecoveryContact=ContactRecoveryCode=RecoveryPassword=RecoveryConfirmPassword=ResetCode="";
        _recoveryChallenge=Guid.Empty;Password.Value="";Message="";
    }
    [RelayCommand]
    private async Task SendRecoveryCodeAsync()
    {
        if(IsBusy)return;
        if(string.IsNullOrWhiteSpace(RecoveryContact)){Message="请填写注册时已验证的邮箱或手机号。";return;}
        await IsBusyFor(async()=>
        {
            try
            {
                var result=await _appEnvironmentService.IdentityService.RequestContactCodeAsync(new(RecoveryChannelIndex==0?"email":"sms",RecoveryContact.Trim()),true);
                _recoveryChallenge=result.ChallengeId;ContactRecoveryCode="";Message=result.Message;
            }
            catch(Exception ex){Message=ex is HttpRequestException or TaskCanceledException?"验证码服务暂不可用，请稍后重试。":ex.Message;}
        });
    }
    [RelayCommand]
    private async Task CompleteContactRecoveryAsync()
    {
        if(IsBusy)return;
        if(_recoveryChallenge==Guid.Empty||string.IsNullOrWhiteSpace(ContactRecoveryCode)||string.IsNullOrWhiteSpace(RecoveryPassword)
            ||RecoveryPassword.Length<8||RecoveryPassword!=RecoveryConfirmPassword)
        {Message="请先获取验证码，并填写两次一致且至少 8 位的新密码。";return;}
        await IsBusyFor(async()=>
        {
            try
            {
                Message=await _appEnvironmentService.IdentityService.CompleteContactRecoveryAsync(new(_recoveryChallenge,ContactRecoveryCode.Trim(),RecoveryPassword,RecoveryConfirmPassword));
                IsContactRecovery=false;ContactRecoveryCode=RecoveryPassword=RecoveryConfirmPassword="";_recoveryChallenge=Guid.Empty;Password.Value="";
            }
            catch(Exception ex){Message=ex is HttpRequestException or TaskCanceledException?"网络暂不可用，请稍后重试；如刚才已成功，请直接使用新密码登录。":ex.Message;}
        });
    }
    [ObservableProperty] private string _resetCode="";
    [ObservableProperty] private string _recoveryPassword="";
    [ObservableProperty] private string _recoveryConfirmPassword="";

    [RelayCommand]
    private void TogglePasswordRecovery()
    {
        IsPasswordRecovery=!IsPasswordRecovery;
        IsContactRecovery=false;_recoveryChallenge=Guid.Empty;ContactRecoveryCode="";
        ResetCode=RecoveryPassword=RecoveryConfirmPassword="";Password.Value="";Message="";
    }

    [RelayCommand]
    private async Task CompletePasswordResetAsync()
    {
        if(IsBusy)return;
        if(string.IsNullOrWhiteSpace(UserName.Value)||string.IsNullOrWhiteSpace(ResetCode)||string.IsNullOrWhiteSpace(RecoveryPassword)
            ||RecoveryPassword.Length<8||RecoveryPassword!=RecoveryConfirmPassword)
        {Message="请填写用户名、复位码及至少 8 位的新密码，并确认两次密码一致。";return;}
        await IsBusyFor(async()=>
        {
            try
            {
                Message=await _appEnvironmentService.IdentityService.CompletePasswordResetAsync(new(UserName.Value.Trim(),ResetCode.Trim(),RecoveryPassword,RecoveryConfirmPassword));
                IsPasswordRecovery=false;ResetCode=RecoveryPassword=RecoveryConfirmPassword="";Password.Value="";
            }
            catch(Exception ex){Message=ex is HttpRequestException or TaskCanceledException?"网络暂不可用，请稍后重试；如果刚才已成功，请直接用新密码登录。":ex.Message;}
        });
    }

    [ObservableProperty] private bool _isMock;

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(MockSignInCommand))]
    private bool _isValid;

    [ObservableProperty] private string _loginUrl;

    [ObservableProperty] private ValidatableObject<string> _password = new();

    [ObservableProperty] private ValidatableObject<string> _userName = new();

    public LoginViewModel(
        IOpenUrlService openUrlService, IAppEnvironmentService appEnvironmentService,
        INavigationService navigationService, ISettingsService settingsService)
        : base(navigationService)
    {
        _settingsService = settingsService;
        _openUrlService = openUrlService;
        _appEnvironmentService = appEnvironmentService;

        InvalidateMock();
    }

    public override async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        base.ApplyQueryAttributes(query);

        if (query.ValueAsBool("Logout"))
        {
            await PerformLogoutAsync();
        }
    }

    public override Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(IsValid))]
    private async Task MockSignInAsync()
    {
        await IsBusyFor(
            async () =>
            {
                var isAuthenticated = false;

                try
                {
                    await Task.Delay(1000);

                    isAuthenticated = true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[SignIn] Error signing in: {ex}");
                }

                if (isAuthenticated)
                {
                    NavigationService.SetAuthenticationState(true);
                    await Shell.Current.GoToAsync("//Main/Map");
                    (Shell.Current as AppShell)?.RemoveCatalogRegistrationPages();
                }
            });
    }

    [RelayCommand]
    private async Task SignInAsync()
    {
        await IsBusyFor(
            async () =>
            {
                var loginSuccess = !string.IsNullOrWhiteSpace(UserName.Value) && !string.IsNullOrWhiteSpace(Password.Value)
                    ? await _appEnvironmentService.IdentityService.SignInAsync(UserName.Value, Password.Value)
                    : await _appEnvironmentService.IdentityService.SignInAsync();

                if (loginSuccess)
                {
                    Message = string.Empty;
                    var user = await _appEnvironmentService.IdentityService.GetUserInfoAsync();
                    var isAuthenticated = !user.IsGuestIdentity && !string.IsNullOrWhiteSpace(user.UserId);
                    NavigationService.SetAuthenticationState(isAuthenticated);
                    if (Shell.Current is AppShell shell)
                    {
                        var tab = isAuthenticated ? ManagementNavigationPolicy.GetTab(user.Roles) : ManagementTab.None;
                        shell.SetPlatformAdmin(tab == ManagementTab.Maintenance);
                        shell.SetShopAdmin(tab == ManagementTab.Operations);
                    }

                    WeakReferenceMessenger.Default.Send(new eShop.ClientApp.Messages.UserProfileUpdatedMessage());
                    await Shell.Current.GoToAsync("//Main/Map");
                    (Shell.Current as AppShell)?.RemoveCatalogRegistrationPages();
                }
                else Message = "登录失败，请检查用户名、密码或账号状态；如客服已复位，请点击“提供一次性复位码”。";
            });
    }

    [RelayCommand]
    private Task RegisterAsync()
    {
        return NavigationService.NavigateToAsync("Registration");
    }

    [RelayCommand]
    private async Task PerformLogoutAsync()
    {
        await _appEnvironmentService.IdentityService.SignOutAsync();

        NavigationService.SetAuthenticationState(false);
        WeakReferenceMessenger.Default.Send(new eShop.ClientApp.Messages.UserProfileUpdatedMessage());

        _settingsService.UseFakeLocation = false;

        UserName.Value = string.Empty;
        Password.Value = string.Empty;
    }

    [RelayCommand]
    private void Validate()
    {
        IsValid = UserName.Validate() && Password.Validate();
    }

    private void AddValidations()
    {
        UserName.Validations.Add(new IsNotNullOrEmptyRule<string> {ValidationMessage = "A username is required."});
        Password.Validations.Add(new IsNotNullOrEmptyRule<string> {ValidationMessage = "A password is required."});
    }

    public void InvalidateMock()
    {
        IsMock = false; //_settingsService.UseMocks;
    }
}
