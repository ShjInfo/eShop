#nullable enable
using eShop.ClientApp.Services.Help;

namespace eShop.ClientApp.Views.Help;

public sealed class HelpErrorCard : Border
{
    public HelpErrorCard(HelpSheet sheet, HelpService service, HelpContext context, int? statusCode = null)
    {
        var topic = service.ResolveFailure(context, statusCode);
        AutomationId = "HelpErrorCard";
        Padding = 12;
        StrokeThickness = 2;
        this.SetAppTheme<Brush>(StrokeProperty, new SolidColorBrush(Color.FromArgb("#A61B1B")),
            new SolidColorBrush(Color.FromArgb("#FF9999")));
        var reason = new Label { Text = $"原因：{topic.Summary}" };
        var next = topic.Blocks.OfType<HelpParagraph>().FirstOrDefault()?.Text
            ?? "请检查当前店铺和操作状态，再查看帮助。";
        var action = new Label { Text = $"怎么办：{next}" };
        var button = new HelpButton(sheet, service, () => context, topic.Key, "查看帮助", automationId: "HelpErrorButton");
        Content = new VerticalStackLayout { Spacing = 6, Children = { reason, action, button } };
    }
}
