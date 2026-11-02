using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Feedback;
using eShop.ClientApp.Services.RequestProvider;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.AppEnvironment;

namespace eShop.ClientApp.ViewModels;

public partial class RegistrationViewModel(
    IRequestProvider requests,
    ISettingsService settings,
    INavigationService navigation,
    IUserFeedbackService feedback,
    IDialogService dialog,
    IAppEnvironmentService appEnvironment) : ObservableObject
{
    public void ResetForm()
    {
        UserName = Password = ConfirmPassword = Message = string.Empty;
        IsBusy = false;
    }

    [ObservableProperty] private string _userName = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _confirmPassword = string.Empty;
    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private bool _isBusy;

    [RelayCommand]
    private async Task RegisterAsync()
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(UserName) || string.IsNullOrWhiteSpace(Password) || Password != ConfirmPassword)
        {
            Message = "请输入用户名，并确认两次密码一致。";
            return;
        }

        IsBusy = true;
        Message = string.Empty;
        try
        {
            // 注册接口沿用当前会话（游客）令牌，服务端据此把游客身份升级为注册客户。
            var token = (await settings.GetUserTokenAsync())?.AccessToken ?? string.Empty;
            var endpoint = $"{settings.IdentityEndpointBase.TrimEnd('/')}/api/identity/account/register";
            var result = await requests.PostAsync<RegisterRequest, RegisterResponse>(
                endpoint,
                new RegisterRequest(UserName.Trim(), Password, ConfirmPassword),
                token);

            var successMessage = string.IsNullOrWhiteSpace(result?.Message) ? "注册成功，请登录。" : result.Message.Trim();
            Message = successMessage;
            appEnvironment.IdentityService.MarkRegisteredAccountForMachine();
            var signedIn = await appEnvironment.IdentityService.SignInAsync(UserName.Trim(), Password);
            if (signedIn)
            {
                navigation.SetAuthenticationState(true);
                await Shell.Current.GoToAsync("//Main/Catalog");
                return;
            }
            // 账号注册只创建凭据，不会建立登录会话：提示后回到上一页（通常是登录页），
            // 由用户用刚注册的账号完成一次身份登录。
            await dialog.ShowAlertAsync($"{successMessage}\n请使用刚注册的账号登录。", "注册成功", "确定");
            await navigation.PopAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Registration] Register failed: {ex}");
            Message = feedback.PublishException(ex, "注册失败", "注册失败，请检查网络后重试。").Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
