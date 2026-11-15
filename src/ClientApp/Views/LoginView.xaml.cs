namespace eShop.ClientApp.Views;

public partial class LoginView
{
    private readonly LoginViewModel _viewModel;

    public LoginView(LoginViewModel viewModel)
    {
        BindingContext = _viewModel = viewModel;
        InitializeComponent();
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
