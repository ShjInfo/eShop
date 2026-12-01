namespace eShop.ClientApp.Views;

internal static class PageChromeButton
{
    internal static Button Create(bool collapse, string id)
    {
        var button = new Button { Text = collapse ? "▲" : "▼", AutomationId = id, FontSize = 12, Padding = 0,
            MinimumHeightRequest = 0, HeightRequest = collapse ? 18 : 22, WidthRequest = 72,
            BackgroundColor = Colors.Transparent, BorderWidth = 0, CornerRadius = 0, VerticalOptions = LayoutOptions.Center };
        button.SetAppThemeColor(Button.TextColorProperty, Color.FromArgb("#155E63"), Colors.White);
        var description = collapse ? "收起顶栏和导航，全屏显示" : "恢复顶栏和导航，退出全屏";
        SemanticProperties.SetDescription(button, description); ToolTipProperties.SetText(button, description);
        return button;
    }
}
