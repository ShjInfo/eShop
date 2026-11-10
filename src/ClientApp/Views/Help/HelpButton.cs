#nullable enable
using eShop.ClientApp.Services.Help;

namespace eShop.ClientApp.Views.Help;

public sealed class HelpButton : Button
{
    public HelpButton(HelpSheet sheet, HelpService service, Func<HelpContext> getContext,
        string? topicKey = null, string text = "?", int? statusCode = null, string automationId = "HelpPageButton")
    {
        Text = text;
        ApplyColors(this);
        AutomationId = automationId;
        MinimumWidthRequest = 44;
        MinimumHeightRequest = 44;
        HorizontalOptions = LayoutOptions.Start;
        SemanticProperties.SetDescription(this, text == "?" ? "查看上下文帮助" : text);

        Clicked += (_, _) =>
        {
            var context = getContext();
            var topic = service.Find(topicKey, context) ?? service.Resolve(context, statusCode);
            sheet.Show(topic, context);
        };
    }

    internal static void ApplyColors(Button button)
    {
        button.SetAppThemeColor(BackgroundColorProperty, Color.FromArgb("#005B55"), Color.FromArgb("#B4E5DD"));
        button.SetAppThemeColor(TextColorProperty, Colors.White, Color.FromArgb("#102B28"));
    }
}
