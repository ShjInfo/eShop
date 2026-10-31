namespace eShop.ClientApp.Views;

public partial class ProfileView
{
    public ProfileView(ProfileViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
    }

    private void PasswordRevealPressed(object sender, EventArgs e)
    {
        if (BindingContext is ProfileViewModel vm) vm.ShowPasswordCommand.Execute(null);
    }

    private void PasswordRevealReleased(object sender, EventArgs e)
    {
        if (BindingContext is ProfileViewModel vm) vm.HidePasswordCommand.Execute(null);
    }
}
