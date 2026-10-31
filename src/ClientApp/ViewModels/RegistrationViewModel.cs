using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.RequestProvider;
using eShop.ClientApp.Services.Settings;
namespace eShop.ClientApp.ViewModels;
public partial class RegistrationViewModel(IRequestProvider requests, ISettingsService settings, INavigationService navigation) : ObservableObject
{
 public void ResetForm() { UserName = Password = ConfirmPassword = Message = string.Empty; IsBusy = false; }
 [ObservableProperty] private string _userName = string.Empty; [ObservableProperty] private string _password = string.Empty; [ObservableProperty] private string _confirmPassword = string.Empty; [ObservableProperty] private string _message = string.Empty; [ObservableProperty] private bool _isBusy;
 [RelayCommand] private async Task RegisterAsync(){ if(string.IsNullOrWhiteSpace(UserName)||string.IsNullOrWhiteSpace(Password)||Password!=ConfirmPassword){Message="请输入用户名，并确认两次密码一致。";return;} IsBusy=true; try{var token=(await settings.GetUserTokenAsync())?.AccessToken??string.Empty; var r=await requests.PostAsync<RegisterRequest,RegisterResponse>($"{settings.IdentityEndpointBase.TrimEnd('/')}/api/identity/account/register",new RegisterRequest(UserName,Password,ConfirmPassword),token); Message=r?.Message??"注册成功，请登录。"; await navigation.NavigateToAsync("//Main/LoginAccount");}catch(Exception ex){Message=ex.Message;}finally{IsBusy=false;} }
 public sealed record RegisterRequest(string UserName,string Password,string ConfirmPassword); public sealed record RegisterResponse(string Message,string UserId);
}
