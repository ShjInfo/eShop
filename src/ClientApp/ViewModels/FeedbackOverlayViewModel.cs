using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using eShop.ClientApp.Services.Feedback;

namespace eShop.ClientApp.ViewModels;

public sealed class FeedbackOverlayViewModel : ObservableObject
{
    private readonly IUserFeedbackService _feedbackService;

    public FeedbackOverlayViewModel(IUserFeedbackService feedbackService)
    {
        _feedbackService = feedbackService;
    }

    public ObservableCollection<FeedbackMessage> Messages => _feedbackService.Messages;
    public IUserFeedbackService FeedbackService => _feedbackService;

    public void Dismiss(FeedbackMessage message)
    {
        // The overlay owns visibility; the shared history remains available to the debug view.
        OnPropertyChanged(nameof(Messages));
    }
}
