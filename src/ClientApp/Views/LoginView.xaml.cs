namespace eShop.ClientApp.Views;

public partial class LoginView
{
    private readonly LoginViewModel _viewModel;

    public LoginView(LoginViewModel viewModel)
    {
        BindingContext = _viewModel = viewModel;
        InitializeComponent();
        TaskPageNavigation.Attach(this,"取消登录","//Main/Map",fullscreen:false,mayLeave:()=>
        {
            if (viewModel.IsBusy) throw new InvalidOperationException("认证请求正在处理，请稍后再取消。");
            viewModel.ClearAuthenticationDraft(); return Task.FromResult(true);
        },fallbackAction:AuthenticationPageNavigation.ReturnToBrowsingAsync,backIconOnly:true);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        _viewModel.InvalidateMock();
    }

    // 键盘上的“下一项”：输入完用户名直接跳到密码框，键盘不必收起再点一次。
    private void OnUserNameCompleted(object sender, EventArgs e)
    {
        if(_viewModel.IsPasswordRecovery)ResetCodeEntry.Focus();else PasswordEntry.Focus();
    }
}
