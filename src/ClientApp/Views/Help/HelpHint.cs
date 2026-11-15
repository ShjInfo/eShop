#nullable enable
using eShop.ClientApp.Services.Help;

namespace eShop.ClientApp.Views.Help;

public sealed class HelpHint : Grid
{
    private readonly Label _hint = new() { VerticalOptions = LayoutOptions.Center };
    private readonly HelpButton _button;
    private readonly HelpService _service;
    private readonly Func<HelpContext> _getContext;
    private readonly bool _includeAction;

    public string HelpTopicKey { get; }

    public HelpHint(HelpSheet sheet, HelpService service, Func<HelpContext> getContext, string helpTopicKey, bool includeAction = false)
    {
        _service = service;
        _getContext = getContext;
        _includeAction = includeAction;
        HelpTopicKey = helpTopicKey;
        _button = new HelpButton(sheet, service, getContext, helpTopicKey, automationId: "HelpFieldButton");
        ColumnSpacing = 8;
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        this.Add(_button, 0, 0);
        this.Add(_hint, 1, 0);
        Refresh();
    }

    public void Refresh()
    {
        var topic = _service.Find(HelpTopicKey, _getContext());
        IsVisible = topic is not null;
        var action = _includeAction ? topic?.Blocks.OfType<HelpParagraph>().FirstOrDefault()?.Text : null;
        _hint.Text = action is null ? topic?.Summary ?? "" : $"{topic!.Summary}{Environment.NewLine}{action}";
        SemanticProperties.SetDescription(_button, topic is null ? "查看字段帮助" : $"查看{topic.Title}帮助");
    }
}
