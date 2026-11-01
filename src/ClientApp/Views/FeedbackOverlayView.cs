 #nullable enable
using System.Collections.Specialized;
using eShop.ClientApp.Services.Feedback;
using eShop.ClientApp.ViewModels;
using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

public sealed class FeedbackOverlayView : Grid
{
    private readonly FeedbackOverlayViewModel _viewModel;
    private readonly VerticalStackLayout _messagesLayout = new()
    {
        Spacing = 8,
        MaximumWidthRequest = 560,
        HorizontalOptions = LayoutOptions.Center
    };
    private readonly HashSet<FeedbackMessage> _dismissedMessages = new();

    public FeedbackOverlayView(FeedbackOverlayViewModel viewModel)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        IsVisible = false;
        InputTransparent = false;
        ZIndex = 10000;
        Padding = new Thickness(12, 18, 12, 0);
        VerticalOptions = LayoutOptions.Start;
        HorizontalOptions = LayoutOptions.Fill;

        Children.Add(_messagesLayout);
        _viewModel.Messages.CollectionChanged += OnMessagesChanged;
        _feedbackService.ConnectionChanged += OnConnectionChanged;
        Rebuild();
    }

    private IUserFeedbackService _feedbackService => _viewModel.FeedbackService;

    private void OnConnectionChanged(object? sender, EventArgs e) => MainThread.BeginInvokeOnMainThread(Rebuild);

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        MainThread.BeginInvokeOnMainThread(Rebuild);

    private void Rebuild()
    {
        _messagesLayout.Children.Clear();
        if (_feedbackService.IsConnecting)
        {
            _messagesLayout.Children.Add(new Border
            {
                BackgroundColor = Color.FromArgb("#F2FFFFFF"),
                Stroke = Colors.SteelBlue,
                StrokeThickness = 2,
                StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(10) },
                Padding = 12,
                Content = new HorizontalStackLayout
                {
                    Spacing = 10,
                    Children = { new ActivityIndicator { IsRunning = true }, new Label { Text = _feedbackService.ConnectionMessage, TextColor = Colors.Black, VerticalOptions = LayoutOptions.Center } }
                }
            });
        }
        foreach (var feedback in _viewModel.Messages.Take(4).Where(message => !_dismissedMessages.Contains(message)))
        {
            var accent = feedback.Level switch
            {
                FeedbackLevel.Success => Colors.Green,
                FeedbackLevel.Warning => Colors.DarkOrange,
                FeedbackLevel.Error => Colors.Firebrick,
                _ => Colors.SteelBlue
            };

            var closeButton = new Button
            {
                Text = "×",
                FontSize = 18,
                Padding = new Thickness(8, 0),
                BackgroundColor = Colors.Transparent,
                TextColor = accent,
                Command = new Command(() => Dismiss(feedback))
            };
            Grid.SetColumn(closeButton, 1);

            _messagesLayout.Children.Add(
                new Border
                {
                    BackgroundColor = Color.FromArgb("#E6FFFFFF"),
                    Stroke = accent,
                    StrokeThickness = 2,
                    StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(10) },
                    Padding = new Thickness(12, 8),
                    HorizontalOptions = LayoutOptions.Fill,
                    Content = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitionCollection
                        {
                            new ColumnDefinition(GridLength.Star),
                            new ColumnDefinition(GridLength.Auto)
                        },
                        Children =
                        {
                            new VerticalStackLayout
                            {
                                Spacing = 2,
                                Children =
                                {
                                    new Label { Text = feedback.DisplayTitle, FontAttributes = FontAttributes.Bold, TextColor = accent },
                                    new Label { Text = feedback.Message, LineBreakMode = LineBreakMode.WordWrap, TextColor = Colors.Black }
                                }
                            },
                            closeButton
                        }
                    }
                });

            _ = DismissAfterDelayAsync(feedback);
        }

        IsVisible = _messagesLayout.Children.Count > 0;
    }

    private void Dismiss(FeedbackMessage feedback)
    {
        _viewModel.Dismiss(feedback);
        _dismissedMessages.Add(feedback);
        Rebuild();
    }

    private async Task DismissAfterDelayAsync(FeedbackMessage feedback)
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (_viewModel.Messages.Contains(feedback))
        {
            MainThread.BeginInvokeOnMainThread(() => Dismiss(feedback));
        }
    }
}
