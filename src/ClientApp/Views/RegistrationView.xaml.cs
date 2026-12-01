namespace eShop.ClientApp.Views;

public partial class RegistrationView : ContentPageBase
{
    private readonly RegistrationViewModel _viewModel;

    public RegistrationView(RegistrationViewModel viewModel)
    {
        BindingContext = _viewModel = viewModel;
        InitializeComponent();
        TaskPageNavigation.Attach(this,"取消注册","//Main/Map",fullscreen:false,mayLeave:()=>
        {
            if (viewModel.IsBusy) throw new InvalidOperationException("注册或验证请求正在处理，请稍后再取消。");
            viewModel.ResetForm(); return Task.FromResult(true);
        },fallbackAction:AuthenticationPageNavigation.ReturnToBrowsingAsync,backIconOnly:true);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.ResetForm();
    }

    // 键盘上的“下一项”：逐个把焦点交给下一个输入框，最后一项用 Go 直接提交注册。
    private void OnUserNameCompleted(object sender, EventArgs e)
    {
        PasswordEntry.Focus();
    }

    private void OnPasswordCompleted(object sender, EventArgs e)
    {
        ConfirmPasswordEntry.Focus();
    }

    private async void OnLoginClicked(object sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("//Login");
    }
}
