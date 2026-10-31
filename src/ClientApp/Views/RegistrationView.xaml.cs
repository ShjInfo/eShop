namespace eShop.ClientApp.Views;
public partial class RegistrationView : ContentPageBase { private readonly ViewModels.RegistrationViewModel vm; public RegistrationView(ViewModels.RegistrationViewModel vm) { BindingContext = this.vm = vm; InitializeComponent(); } protected override void OnAppearing() { base.OnAppearing(); vm.ResetForm(); } }
