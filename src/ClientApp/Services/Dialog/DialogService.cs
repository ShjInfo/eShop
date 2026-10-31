namespace eShop.ClientApp.Services;

public class DialogService : IDialogService
{
    public Task ShowAlertAsync(string message, string title, string buttonLabel)
    {
        return AppShell.Current.DisplayAlertAsync(title, message, buttonLabel);
    }

    public Task<bool> ShowConfirmationAsync(string message, string title, string accept, string cancel)
    {
        return AppShell.Current.DisplayAlertAsync(title, message, accept, cancel);
    }
}
