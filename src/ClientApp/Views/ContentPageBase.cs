using eShop.ClientApp.ViewModels.Base;
using eShop.ClientApp.Services.Feedback;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp.Views;

public abstract class ContentPageBase : ContentPage
{
    private bool _feedbackOverlayAttached;
    private IUserFeedbackService _feedbackService = null!;

    public ContentPageBase()
    {
        NavigationPage.SetBackButtonTitle(this, string.Empty);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        AttachFeedbackOverlay();

        if (BindingContext is not IViewModelBase ivmb)
        {
            return;
        }

        try
        {
            await ivmb.InitializeAsyncCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to initialize {GetType().Name}: {ex}");
        }
    }

    protected override void OnDisappearing()
    {
        // Feedback belongs to the page operation that produced it. Clear the
        // shared queue when navigating away so a message from ProfileView does
        // not reappear over RegistrationView or another destination.
        if (_feedbackOverlayAttached)
            _feedbackService.Clear();
        base.OnDisappearing();
    }

    private void AttachFeedbackOverlay()
    {
        if (_feedbackOverlayAttached || Content is null)
            return;

        var services = Handler?.MauiContext?.Services ?? Application.Current?.Handler?.MauiContext?.Services;
        var feedbackService = services?.GetService<IUserFeedbackService>();
        if (feedbackService is null)
            return;

        _feedbackService = feedbackService;
        var originalContent = Content;
        var root = new Grid();
        root.Children.Add(originalContent);
        root.Children.Add(new FeedbackOverlayView(new FeedbackOverlayViewModel(feedbackService)));
        Content = root;
        _feedbackOverlayAttached = true;
    }
}
