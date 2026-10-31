namespace eShop.ClientApp.Services;

public interface IDialogService
{
    Task ShowAlertAsync(string message, string title, string buttonLabel);
    Task<bool> ShowConfirmationAsync(string message, string title, string accept, string cancel);
}
