using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Views.Help;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPurchasingView
{
    private readonly HelpService _purchasingHelp = new();
    private readonly VerticalStackLayout _helpHeader = new();
    private readonly VerticalStackLayout _errorHelp = new();
    private readonly Label _writeHelp = new() { AutomationId = "PurchasingWriteHelp" };
    private readonly Label _detailWriteHelp = new();
    private readonly Label _editorWriteHelp = new();
    private readonly Label _documentHelp = new() { AutomationId = "PurchasingDocumentHelp" };
    private HelpSheet _helpSheet;
    private string _documentHelpKey;

    private string PurchasingHelpKey => _documentHelpKey ?? (IsReports ? _kind.SelectedIndex switch
    {
        4 => HelpKeys.Stocktake,
        5 => HelpKeys.Transfer,
        _ => null
    } : IsPayables ? null : HelpKeys.Receiving);

    private HelpContext PurchasingContext()
    {
        var parts = PurchasingHelpKey?.Split('/', 2);
        return new(parts?[0] ?? _route.Section, parts?[1], Role, _capabilities?.FeatureVersion ?? 0,
            _capabilities?.WriteMode ?? 0, null, null);
    }

    private void SetPurchasingHelp(string key = null, string documentReason = null)
    {
        _documentHelpKey = key;
        _documentHelp.Text = documentReason;
        _documentHelp.IsVisible = documentReason is not null;
        _errorHelp.Children.Clear();
        _helpSheet.Close();
        UpdatePurchasingHelp();
    }

    private void UpdatePurchasingHelp()
    {
        var context = PurchasingContext();
        var key = PurchasingHelpKey;
        var restriction = key is null || _capabilities is null ? null :
            !_capabilities.InventoryEnabled ? _purchasingHelp.Find(HelpKeys.InventoryNotEnabled, context) :
            _purchasingHelp.WriteRestriction(context, CanStock, 8);
        var headerKey = restriction is not null &&
            (_purchasingHelp.Find(key, context) is null || !_capabilities.InventoryEnabled) ? restriction.Key : key;
        if (_helpHeader.Children.FirstOrDefault() is not HelpHint current || current.HelpTopicKey != headerKey)
        {
            _helpHeader.Children.Clear();
            if (headerKey is not null)
                _helpHeader.Children.Add(new HelpHint(_helpSheet, _purchasingHelp, PurchasingContext, headerKey));
        }
        if (_helpHeader.Children.FirstOrDefault() is HelpHint hint)
            hint.Refresh();

        var next = restriction?.Blocks.OfType<HelpParagraph>().FirstOrDefault()?.Text;
        var reason = restriction is null ? "" : $"{restriction.Summary} {next}";
        _writeHelp.Text = _detailWriteHelp.Text = _editorWriteHelp.Text = reason;
        _writeHelp.IsVisible = _detailWriteHelp.IsVisible = _editorWriteHelp.IsVisible = restriction is not null;
        foreach (var fieldHint in _editor.Children.OfType<HelpHint>())
            fieldHint.Refresh();
    }

    private void AddPurchasingFieldHelp(string topic) =>
        _editor.Children.Add(new HelpHint(_helpSheet, _purchasingHelp, PurchasingContext, topic, includeAction: true));

    private void ShowPurchasingFailureHelp(Exception error)
    {
        if (PurchasingHelpKey is null)
            return;
        var (code, status) = error switch
        {
            ShopOperationsRequestException request => (request.ProblemType, (int?)request.Status),
            HttpRequestException or OperationCanceledException => (null, (int?)503),
            FormatException => (null, (int?)400),
            _ => (null, (int?)null)
        };
        if (status is null)
            return;
        var context = PurchasingContext() with { ErrorCode = code };
        _errorHelp.Children.Add(new HelpErrorCard(_helpSheet, _purchasingHelp, context, status));
        ScrollTo(_message);
    }
}
