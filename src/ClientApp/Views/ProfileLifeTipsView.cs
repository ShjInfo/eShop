using CommunityToolkit.Maui.Views;
using eShop.LifeTips;
using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

internal sealed class ProfileLifeTipsView : VerticalStackLayout
{
    public ProfileLifeTipsView()
    {
        Spacing = 8;
        IsVisible = false;
        AutomationId = "ProfileLifeTips";
    }

    public void Show(IReadOnlyList<LifeTip> tips)
    {
        Children.Clear();
        IsVisible = tips.Count > 0;
        if (!IsVisible) return;

        var title = new Label { Text = "今日生活小贴士", FontSize = 16, FontAttributes = FontAttributes.Bold };
        SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level2);
        Add(title);
        foreach (var tip in tips)
            Add(TipCard(tip));
    }

    private static Border TipCard(LifeTip tip)
    {
        var title = new Label { Text = tip.Title, FontSize = 16, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap };
        var advice = new Label { Text = tip.Advice, FontSize = 14, LineBreakMode = LineBreakMode.WordWrap };
        var chevron = new Label { Text = "⌄", FontSize = 18, HorizontalTextAlignment = TextAlignment.End };
        AutomationProperties.SetIsInAccessibleTree(chevron, false);
        var header = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)],
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = 8, RowSpacing = 4, Padding = new Thickness(12, 10), MinimumHeightRequest = 44
        };
        header.Add(title, 0, 0);
        header.Add(chevron, 1, 0);
        header.Add(advice, 0, 1);
        Grid.SetColumnSpan(advice, 2);
        SemanticProperties.SetHint(header, "点按展开或收起步骤");

        var steps = new VerticalStackLayout { Spacing = 6, Padding = new Thickness(12, 0, 12, 12) };
        for (var i = 0; i < tip.Steps.Length; i++)
            steps.Add(new Label { Text = $"{i + 1}. {tip.Steps[i]}", FontSize = 15, LineBreakMode = LineBreakMode.WordWrap });

        var expander = new Expander { Header = header, Content = steps, AutomationId = $"ProfileLifeTip_{tip.Id}" };
        expander.ExpandedChanged += (_, _) => chevron.Text = expander.IsExpanded ? "⌃" : "⌄";
        var card = new Border { Content = expander, StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 8 } };
        card.SetAppThemeColor(BackgroundColorProperty, Color.FromArgb("#F3F8F4"), Color.FromArgb("#26332C"));
        card.SetAppTheme<Brush>(Border.StrokeProperty, new SolidColorBrush(Color.FromArgb("#DCE8E0")),
            new SolidColorBrush(Color.FromArgb("#40544A")));
        return card;
    }
}
