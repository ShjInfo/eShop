#nullable enable
using eShop.ClientApp.Services.Help;

namespace eShop.ClientApp.Views.Help;

public sealed class HelpChecklist : VerticalStackLayout
{
    public HelpChecklist(HelpTopic topic)
    {
        Spacing = 10;
        Children.Add(new Label { Text = topic.Title, FontSize = 22, FontAttributes = FontAttributes.Bold });
        Children.Add(new Label { Text = topic.Summary });
        Children.Add(new Label { Text = "勾选仅用于本次自查，不提交业务操作。" });
        foreach (var step in topic.Blocks.OfType<HelpSteps>().SelectMany(block => block.Steps))
        {
            var check = new CheckBox { VerticalOptions = LayoutOptions.Center };
            SemanticProperties.SetDescription(check, step);
            var row = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) }
            };
            row.Add(check, 0, 0);
            row.Add(new Label { Text = step, VerticalOptions = LayoutOptions.Center }, 1, 0);
            Children.Add(row);
        }
        foreach (var warning in topic.Blocks.OfType<HelpWarning>())
            Children.Add(new Label { Text = warning.Text, FontAttributes = FontAttributes.Bold });
    }
}
