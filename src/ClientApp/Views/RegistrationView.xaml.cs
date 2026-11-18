namespace eShop.ClientApp.Views;

public partial class RegistrationView : ContentPageBase
{
    private readonly RegistrationViewModel _viewModel;

    public RegistrationView(RegistrationViewModel viewModel)
    {
        BindingContext = _viewModel = viewModel;
        InitializeComponent();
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
