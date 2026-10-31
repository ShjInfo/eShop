namespace ClientApp.UnitTests.Mocks;

public class MockDialogService : IDialogService
{
    public Task ShowAlertAsync(string message, string title, string buttonLabel)
    {
        return Task.CompletedTask;
    }

    public Task<bool> ShowConfirmationAsync(string message, string title, string accept, string cancel)
    {
        return Task.FromResult(true);
    }
}

