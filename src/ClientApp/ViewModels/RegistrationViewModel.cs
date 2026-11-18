using eShop.ClientApp.Models.User;
using CommunityToolkit.Mvvm.Messaging;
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
        UserName = Password = ConfirmPassword = Message = Email = PhoneNumber = EmailCode = PhoneCode = string.Empty;
        _emailChallenge=_phoneChallenge=Guid.Empty;
        _emailProof=_phoneProof=null;
        IsBusy = false;
    }

    [ObservableProperty] private string _userName = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _confirmPassword = string.Empty;
    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _email="";
    [ObservableProperty] private string _phoneNumber="";
    [ObservableProperty] private string _emailCode="";
    [ObservableProperty] private string _phoneCode="";
    private Guid _emailChallenge,_phoneChallenge;
    private string _emailProof,_phoneProof;
    partial void OnEmailChanged(string value){_emailChallenge=Guid.Empty;EmailCode="";_emailProof=null;}
    partial void OnPhoneNumberChanged(string value){_phoneChallenge=Guid.Empty;PhoneCode="";_phoneProof=null;}

    [RelayCommand] private Task SendEmailCodeAsync()=>SendContactCodeAsync("email",Email);
    [RelayCommand] private Task SendPhoneCodeAsync()=>SendContactCodeAsync("sms",PhoneNumber);
    private async Task SendContactCodeAsync(string channel,string destination)
    {
        if(IsBusy)return;
        if(string.IsNullOrWhiteSpace(destination)){Message="请先填写要验证的联系方式。";return;}
        IsBusy=true;
        try
        {
            var result=await appEnvironment.IdentityService.RequestContactCodeAsync(new(channel,destination.Trim()),false);
            if(channel=="email"){_emailChallenge=result.ChallengeId;_emailProof=null;EmailCode="";}
            else{_phoneChallenge=result.ChallengeId;_phoneProof=null;PhoneCode="";}
            Message=result.Message;
        }
        catch(Exception ex){Message=ex is HttpRequestException or TaskCanceledException?"验证码服务暂不可用，请稍后重试。":ex.Message;}
        finally{IsBusy=false;}
    }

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
            string emailProof=null,phoneProof=null;
            if(!string.IsNullOrWhiteSpace(Email))
            {
                if(_emailChallenge==Guid.Empty||string.IsNullOrWhiteSpace(EmailCode)){Message="请先获取并填写邮箱验证码。";return;}
                emailProof=_emailProof??= (await appEnvironment.IdentityService.VerifyContactCodeAsync(new(_emailChallenge,EmailCode.Trim()))).VerificationToken;
            }
            if(!string.IsNullOrWhiteSpace(PhoneNumber))
            {
                if(_phoneChallenge==Guid.Empty||string.IsNullOrWhiteSpace(PhoneCode)){Message="请先获取并填写手机验证码。";return;}
                phoneProof=_phoneProof??= (await appEnvironment.IdentityService.VerifyContactCodeAsync(new(_phoneChallenge,PhoneCode.Trim()))).VerificationToken;
            }
            // 注册接口沿用当前会话（游客）令牌，服务端据此把游客身份升级为注册客户。
            var token = (await settings.GetUserTokenAsync())?.AccessToken ?? string.Empty;
            var endpoint = $"{settings.IdentityEndpointBase.TrimEnd('/')}/api/identity/account/register";
            var result = await requests.PostAsync<RegisterRequest, RegisterResponse>(
                endpoint,
                new RegisterRequest(UserName.Trim(), Password, ConfirmPassword,string.IsNullOrWhiteSpace(Email)?null:Email.Trim(),
                    string.IsNullOrWhiteSpace(PhoneNumber)?null:PhoneNumber.Trim(),emailProof,phoneProof),
                token);

            var successMessage = string.IsNullOrWhiteSpace(result?.Message) ? "注册成功，请登录。" : result.Message.Trim();
            Message = successMessage;
            appEnvironment.IdentityService.MarkRegisteredAccountForMachine();
            var signedIn = await appEnvironment.IdentityService.SignInAsync(UserName.Trim(), Password);
            if (signedIn)
            {
                navigation.SetAuthenticationState(true);
                CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(new eShop.ClientApp.Messages.UserProfileUpdatedMessage());
                await Shell.Current.GoToAsync("//Main/Map");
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
