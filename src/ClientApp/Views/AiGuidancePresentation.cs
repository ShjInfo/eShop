namespace eShop.ClientApp.Views;

internal static class AiGuidancePresentation
{
    internal static View Conclusion(string text,string automationId)
    {
        var label=new Label {Text=text,AutomationId=automationId,FontSize=BusinessPageTypography.BodySize,
            FontAttributes=FontAttributes.Bold,LineHeight=1.3,LineBreakMode=LineBreakMode.WordWrap};
        label.SetAppThemeColor(Label.TextColorProperty,Color.FromArgb("#24364B"),Color.FromArgb("#E2E8F0"));
        var card=new Border {Content=label,Padding=12,Stroke=Color.FromArgb("#C9DDED"),StrokeThickness=1,
            StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle {CornerRadius=10}};
        card.SetAppThemeColor(VisualElement.BackgroundColorProperty,Color.FromArgb("#EFF6FF"),Color.FromArgb("#172D4D"));
        return card;
    }
}
