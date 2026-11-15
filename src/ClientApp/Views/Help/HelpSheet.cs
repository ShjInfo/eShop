#nullable enable
using eShop.ClientApp.Services.Help;

namespace eShop.ClientApp.Views.Help;

public sealed class HelpSheet : ContentView
{
    private readonly Border _panel;
    private readonly VerticalStackLayout _body = new() { Spacing = 10 };
    private readonly ScrollView _scroll;
    private readonly Label _title = new() { FontSize = 22, FontAttributes = FontAttributes.Bold };
    private readonly HelpService _service;
    private HelpContext? _context;


    public HelpSheet(HelpService service)
    {
        _service = service;
        IsVisible = false;
        ZIndex = 1;
        BackgroundColor = Color.FromArgb("#66000000");
        AutomationId = "HelpSheet";

        var close = new Button { Text = "关闭", AutomationId = "HelpSheetClose", MinimumHeightRequest = 44 };
        HelpButton.ApplyColors(close);
        close.Clicked += (_, _) => Close();
        SemanticProperties.SetHeadingLevel(_title, SemanticHeadingLevel.Level1);
        var header = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }
        };
        header.Add(_title, 0, 0);
        header.Add(close, 1, 0);
        _scroll = new ScrollView { Content = _body };
        var layout = new Grid
        {
            RowSpacing = 12,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) }
        };
        layout.Add(header, 0, 0);
        layout.Add(_scroll, 0, 1);
        _panel = new Border
        {
            Padding = 18,
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Content = layout
        };
        _panel.SetAppThemeColor(BackgroundColorProperty, Colors.White, Color.FromArgb("#212121"));
        Content = new Grid { Children = { _panel } };
    }

    public void Show(HelpTopic topic, HelpContext context)
    {
        _context = context;
        Render(topic, context);
        IsVisible = true;
    }

    public void Close()
    {
        IsVisible = false;
        _context = null;
        _title.Text = "";
        _body.Children.Clear();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width <= 0 || height <= 0)
            return;

        var wide = DeviceInfo.Idiom == DeviceIdiom.Desktop && width >= 720;
        _panel.HorizontalOptions = wide ? LayoutOptions.End : LayoutOptions.Fill;
        _panel.VerticalOptions = wide ? LayoutOptions.Center : LayoutOptions.End;
        _panel.WidthRequest = wide ? Math.Min(width * 0.42, 480) : -1;
        _panel.HeightRequest = height * 0.8;
    }

    private void Render(HelpTopic topic, HelpContext context)
    {
        _title.Text = topic.Title;
        _body.Children.Clear();
        _body.Children.Add(new Label { Text = topic.Summary });
        foreach (var block in topic.Blocks)
        {
            switch (block)
            {
                case HelpHeading heading:
                    AddHeading(heading.Text);
                    break;
                case HelpParagraph paragraph when paragraph.Text != topic.Summary:
                    _body.Children.Add(new Label { Text = paragraph.Text });
                    break;
                case HelpSteps steps:
                    for (var i = 0; i < steps.Steps.Length; i++)
                        _body.Children.Add(new Label { Text = $"{i + 1}. {steps.Steps[i]}" });
                    break;
                case HelpBullets bullets:
                    foreach (var item in bullets.Items)
                        _body.Children.Add(new Label { Text = $"• {item}" });
                    break;
                case HelpWarning warning:
                    _body.Children.Add(new Label { Text = $"注意：{warning.Text}", FontAttributes = FontAttributes.Bold });
                    break;
                case HelpExample example:
                    _body.Children.Add(new Label { Text = $"例：{example.Text}" });
                    break;
            }
        }

        var related = _service.Related(topic, context);
        if (related.Length == 0)
            return;
        AddHeading("相关主题");
        foreach (var item in related)
        {
            var button = new Button { Text = item.Title, MinimumHeightRequest = 44, HorizontalOptions = LayoutOptions.Start };
            HelpButton.ApplyColors(button);
            button.Clicked += async (_, _) =>
            {
                if (!ReferenceEquals(_context, context))
                    return;
                Render(item, context);
                await _scroll.ScrollToAsync(0, 0, false);
            };
            _body.Children.Add(button);
        }
    }

    private void AddHeading(string text)
    {
        var heading = new Label { Text = text, FontAttributes = FontAttributes.Bold };
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level2);
        _body.Children.Add(heading);
    }
}
