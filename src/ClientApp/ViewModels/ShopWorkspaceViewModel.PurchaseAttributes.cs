using System.Collections.ObjectModel;
using System.Globalization;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.ViewModels;

public sealed record PurchaseAttributeOption(Guid Id, string Label, string DisplayText);

public partial class PurchaseAttributeChoice(string name, PurchaseAttributeOption[] options, int kind, bool required, int control) : ObservableObject
{
    public string Name { get; } = name;
    public PurchaseAttributeOption[] Options { get; } = options;
    [ObservableProperty] private PurchaseAttributeOption _selected = options[0];
    [ObservableProperty] private string _number = "";
    [ObservableProperty] private bool _includeBoolean;
    [ObservableProperty] private bool _booleanValue = options.Any(option => option.Label == "true") && !options.Any(option => option.Label == "false");
    public bool Required => required;
    public string Title => Required ? $"{Name}（必填）" : Name;
    public bool IsDropdown => control == 1 || (control == 0 && kind == 0);
    public bool IsNumber => control == 2 || (control == 0 && kind == 1);
    public bool IsBoolean => control == 3 || (control == 0 && kind == 2);
    public bool IsRadio => control == 4;
    public string RadioGroup { get; } = Guid.NewGuid().ToString("N");
    public string AvailableValues => string.Join("、", Options.Skip(1).Select(option => option.DisplayText));

    public Guid? Resolve()
    {
        if (IsDropdown || IsRadio) return Selected?.Id ?? Guid.Empty;
        if (IsBoolean)
            return IncludeBoolean ? Options.FirstOrDefault(option => option.Label == (BooleanValue ? "true" : "false"))?.Id : Guid.Empty;
        if (string.IsNullOrWhiteSpace(Number)) return Guid.Empty;
        if (!decimal.TryParse(Number, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)) return null;
        return Options.FirstOrDefault(option => option.Label == value.ToString("G29", CultureInfo.InvariantCulture))?.Id;
    }
}

public partial class ShopWorkspaceViewModel
{
    private ShopProduct _purchaseProduct;
    public ObservableCollection<PurchaseAttributeChoice> PurchaseAttributeChoices { get; } = [];
    [ObservableProperty] private bool _isPurchaseAttributePickerVisible;
    [ObservableProperty] private string _purchaseProductName = "";
    [ObservableProperty] private string _purchaseQuantity = "1";

    private void OpenPurchaseAttributes(ShopProduct product)
    {
        _purchaseProduct = product;
        PurchaseProductName = product.Name;
        PurchaseQuantity = "1";
        PurchaseAttributeChoices.Clear();
        foreach (var group in product.Variants.Values.GroupBy(value => value.Attribute, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            PurchaseAttributeChoices.Add(new(group.Key,
                [new(Guid.Empty, "", first.Required ? "请选择" : "不选择"), .. group.Select(value => new PurchaseAttributeOption(
                    value.Id, value.Value, FormatPurchaseAttributeValue(value)))], first.Kind, first.Required, first.Control));
        }
        IsPurchaseAttributePickerVisible = true;
    }

    private static string FormatPurchaseAttributeValue(ShopVariantValue value) => value.Kind switch
    {
        2 => value.Value == "true" ? "是" : "否",
        1 when decimal.TryParse(value.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            => number.ToString(CultureInfo.CurrentCulture),
        _ => value.Value
    };

    [RelayCommand]
    private void ClosePurchaseAttributes()
    {
        _purchaseProduct = null;
        IsPurchaseAttributePickerVisible = false;
        PurchaseAttributeChoices.Clear();
    }

    [RelayCommand]
    private Task ConfirmPurchaseAttributesAsync() => RunAsync(async ct =>
    {
        if (_purchaseProduct is not { } product || CurrentShop is null) return;
        if (!int.TryParse(PurchaseQuantity, out var quantity) || quantity is < 1 or > 999)
        {
            Message = "请输入 1 至 999 的购买数量。";
            return;
        }
        var ids = new List<Guid>();
        foreach (var choice in PurchaseAttributeChoices)
        {
            if (choice.Resolve() is not { } id)
            {
                Message = $"「{choice.Name}」可选值为：{choice.AvailableValues}。";
                return;
            }
            if (id == Guid.Empty && choice.Required)
            {
                Message = $"请选择必填属性「{choice.Name}」。";
                return;
            }
            if (id != Guid.Empty) ids.Add(id);
        }
        await AddPurchaseAsync(product, quantity, ids.Order().ToArray(), ct);
        ClosePurchaseAttributes();
    });

    private async Task AddPurchaseAsync(ShopProduct product, int quantity, Guid[] ids, CancellationToken ct)
    {
        var shopId = CurrentShop.Id;
        var cart = await commerce.GetStoreCartAsync(shopId, ct);
        var existing = cart.Items.FirstOrDefault(line => line.BundleId is null && line.ProductId == product.Id
            && line.AttributeValueIds.SequenceEqual(ids));
        var change = new StoreCartChange(product.Id, (existing?.Quantity ?? 0) + quantity, cart.Revision)
        { AttributeValueIds = ids };
        await commerce.ChangeStoreCartAsync(shopId, change, ct);
        Message = $"「{product.Name}」已加入本店购物车。";
    }
}
