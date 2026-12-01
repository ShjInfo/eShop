namespace eShop.ClientApp.Views;

internal static class AuthenticationPageNavigation
{
    internal static async Task ReturnToBrowsingAsync()
    {
        var shell = Shell.Current;
        if (shell is null) return;
        var main = shell.Items.FirstOrDefault(x => x.Route == "Main");
        var previous = main?.CurrentItem;
        var destination = previous is { IsVisible: true } && previous.CurrentItem is { IsVisible: true } content ? content.Route : "Map";
        // Switching to the root login tab can leave the registration page on an inactive Main stack.
        // Cancelling authentication must not reopen that discarded form on the next tab selection.
        if (main is not null)
            foreach (var section in main.Items)
                foreach (var form in section.Navigation.NavigationStack.Where(x => x is LoginView or RegistrationView).ToArray())
                    section.Navigation.RemovePage(form);
        await shell.GoToAsync("//Main/" + destination);
    }
}
