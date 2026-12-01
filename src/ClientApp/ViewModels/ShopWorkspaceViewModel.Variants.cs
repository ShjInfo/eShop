using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class ProductAttributeSettings : ObservableObject
{
    public long? DefinitionId { get; init; }
    public string[] Controls { get; } = ["按类别自动", "下拉框", "数字输入框", "否 / 是开关", "单选按钮"];
    [ObservableProperty] private bool _required;
    [ObservableProperty] private int _control;
}

public partial class ProductVariantValueDraft : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ProductAttributeSettings Settings { get; init; } = new();
    public bool IsLinked => Settings.DefinitionId.HasValue;
    public bool IsCustom => !IsLinked;
    public string[] Kinds { get; } = ["枚举", "数字", "布尔"];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEnum)), NotifyPropertyChangedFor(nameof(IsNumber)), NotifyPropertyChangedFor(nameof(IsBoolean))]
    private int _kind;
    public bool IsEnum => Kind == 0;
    public bool IsNumber => Kind == 1;
    public bool IsBoolean => Kind == 2;
    public bool BooleanValue
    {
        get => bool.TryParse(Value, out var flag) && flag;
        set => Value = value ? "true" : "false";
    }
    partial void OnKindChanged(int value)
    {
        if (value == 2 && !bool.TryParse(Value, out _)) Value = "false";
    }
    partial void OnValueChanged(string value) => OnPropertyChanged(nameof(BooleanValue));
    public string StorageValue => IsNumber && decimal.TryParse(Value, NumberStyles.Float, CultureInfo.CurrentCulture, out var number)
        ? number.ToString("G29", CultureInfo.InvariantCulture) : Value?.Trim() ?? "";
    public string DisplayValue => IsBoolean ? (BooleanValue ? "是" : "否") : Value;
    public string[] StorageValues => IsEnum
        ? StorageValue.Split('；', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        : [StorageValue];
    private readonly Dictionary<string, Guid> _additionalValueIds = new(StringComparer.OrdinalIgnoreCase);

    public Guid GetValueId(string value)
    {
        if (!_additionalValueIds.TryGetValue(value, out var id))
            _additionalValueIds.Add(value, id = Guid.NewGuid());
        return id;
    }

    [ObservableProperty] private string _attribute = "";
    [ObservableProperty] private string _value = "";
    [ObservableProperty] private string _adjustment = "0";
    [ObservableProperty] private Guid? _imageKey;
    [ObservableProperty] private bool _isSelected;
}

public partial class ProductVariantCombinationDraft(Guid[] valueIds) : ObservableObject
{
    public Guid[] ValueIds { get; } = valueIds;
    [ObservableProperty] private string _adjustment = "0";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private decimal? _effectivePrice;
}

public partial class ProductQuantityPriceDraft : ObservableObject
{
    [ObservableProperty] private string _minimumQuantity = "";
    [ObservableProperty] private string _unitPrice = "0";
}

public partial class ShopWorkspaceViewModel
{
    private ShopVariantConfiguration _promotionMetadata;
    public ObservableCollection<ProductVariantValueDraft> VariantValues { get; } = [];
    public ObservableCollection<ProductVariantCombinationDraft> VariantCombinations { get; } = [];
    public ObservableCollection<ProductQuantityPriceDraft> QuantityPrices { get; } = [];
    [ObservableProperty] private string _previewQuantity = "1";
    [ObservableProperty] private decimal? _previewBasePrice;
    [ObservableProperty] private bool _isVariantEditorVisible;
    [ObservableProperty] private bool _allowsCoupons = true;
    [ObservableProperty] private bool _allowsComments;
    [ObservableProperty] private bool _allowsRatings;
    [ObservableProperty] private bool _isCommentSettingsVisible;
    [ObservableProperty] private string _variantMessage = "";

    partial void OnPriceChanged(string value) => RefreshVariantPrices();

    partial void OnPreviewQuantityChanged(string value) => RefreshVariantPrices();

    private void SetVariants(ShopVariantConfiguration config)
    {
        _promotionMetadata = config;
        foreach (var value in VariantValues) value.PropertyChanged -= VariantDraftChanged;
        foreach (var combination in VariantCombinations) combination.PropertyChanged -= VariantDraftChanged;
        foreach (var tier in QuantityPrices) tier.PropertyChanged -= VariantDraftChanged;
        SetOffer(config?.Offer);
        AllowsCoupons = config?.AllowsCoupons ?? true;
        AllowsComments = config?.AllowsComments ?? false;
        AllowsRatings = config?.AllowsRatings ?? false;
        IsCommentSettingsVisible = false;
        QuantityPrices.Clear();
        PreviewQuantity = "1";
        VariantValues.Clear();
        AttributeDefinitions = [];
        SelectedAttributeDefinition = null;
        VariantCombinations.Clear();
        IsVariantEditorVisible = false;
        VariantMessage = "";
        var linkedSettings = new Dictionary<long, ProductAttributeSettings>();
        foreach (var value in config?.Values ?? [])
        {
            var settings = new ProductAttributeSettings
            {
                DefinitionId = value.DefinitionId, Required = value.Required, Control = value.Control
            };
            if (value.DefinitionId is { } id)
            {
                linkedSettings.TryAdd(id, settings);
                settings = linkedSettings[id];
            }
            var draft = new ProductVariantValueDraft
            {
                Id = value.Id,
                Settings = settings,
                Attribute = value.Attribute,
                Kind = value.Kind,
                Value = value.Kind == 1 && decimal.TryParse(value.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? number.ToString(CultureInfo.CurrentCulture) : value.Value,
                Adjustment = value.PriceAdjustment.ToString(CultureInfo.CurrentCulture), ImageKey = value.ImageKey
            };
            draft.PropertyChanged += VariantDraftChanged;
            VariantValues.Add(draft);
        }
        foreach (var combination in config?.Combinations ?? [])
        {
            var draft = new ProductVariantCombinationDraft(combination.ValueIds.ToArray())
            {
                Adjustment = combination.PriceAdjustment.ToString(CultureInfo.CurrentCulture)
            };
            draft.PropertyChanged += VariantDraftChanged;
            VariantCombinations.Add(draft);
        }
        foreach (var tier in config?.QuantityPrices ?? [])
        {
            var draft = new ProductQuantityPriceDraft
            {
                MinimumQuantity = tier.MinimumQuantity.ToString(CultureInfo.CurrentCulture),
                UnitPrice = tier.UnitPrice.ToString(CultureInfo.CurrentCulture)
            };
            draft.PropertyChanged += VariantDraftChanged;
            QuantityPrices.Add(draft);
        }
        RefreshVariantPrices();
    }

    private void VariantDraftChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProductVariantValueDraft.Attribute) or nameof(ProductVariantValueDraft.Value) or nameof(ProductVariantValueDraft.Kind) or nameof(ProductVariantValueDraft.Adjustment)
            or nameof(ProductQuantityPriceDraft.MinimumQuantity) or nameof(ProductQuantityPriceDraft.UnitPrice))
            RefreshVariantPrices();
    }

    private void RefreshVariantPrices()
    {
        PreviewBasePrice = GetPreviewBasePrice();
        var offer = ReadOffer(out _);
        var previewAt = LocalInstant(OfferPreviewDate, OfferPreviewTime);
        var activeOffer = offer is not null && previewAt >= offer.StartsAt && previewAt < offer.EndsAt ? offer : null;
        PreviewOfferPrice = ApplyOffer(PreviewBasePrice, activeOffer);
        var values = VariantValues.ToDictionary(x => x.Id);
        foreach (var combination in VariantCombinations)
        {
            var selected = combination.ValueIds.Where(values.ContainsKey).Select(id => values[id]).ToArray();
            combination.Description = string.Join(" / ", selected.Select(x => $"{x.Attribute}：{x.DisplayValue}"));
            combination.EffectivePrice = selected.Length == combination.ValueIds.Length
                ? ApplyOffer(CalculateCombinationPrice(PreviewBasePrice, combination, selected), activeOffer)
                : null;
        }
    }

    private decimal? GetPreviewBasePrice()
    {
        if (!decimal.TryParse(Price, out var price) || price < 0
            || !int.TryParse(PreviewQuantity, out var quantity) || quantity < 1)
            return null;

        var threshold = 1;
        foreach (var tier in QuantityPrices)
        {
            if (int.TryParse(tier.MinimumQuantity, out var minimum) && minimum > threshold && minimum <= quantity
                && decimal.TryParse(tier.UnitPrice, out var unitPrice) && unitPrice >= 0)
            {
                threshold = minimum;
                price = unitPrice;
            }
        }
        return price;
    }

    private static decimal? CalculateCombinationPrice(decimal? price, ProductVariantCombinationDraft combination, ProductVariantValueDraft[] selected)
    {
        if (price is not { } total || !decimal.TryParse(combination.Adjustment, out var adjustment))
            return null;
        try
        {
            total += adjustment;
            foreach (var option in selected)
            {
                if (!decimal.TryParse(option.Adjustment, out var amount)) return null;
                total += amount;
            }
            return total >= 0 ? total : null;
        }
        catch (OverflowException) { return null; }
    }

    [RelayCommand]
    private void AddQuantityPrice()
    {
        if (!CanEditMetadata || QuantityPrices.Count >= 100) return;
        var draft = new ProductQuantityPriceDraft();
        draft.PropertyChanged += VariantDraftChanged;
        QuantityPrices.Add(draft);
    }

    [RelayCommand]
    private void RemoveQuantityPrice(ProductQuantityPriceDraft tier)
    {
        if (!CanEditMetadata || tier is null || !QuantityPrices.Remove(tier)) return;
        tier.PropertyChanged -= VariantDraftChanged;
        RefreshVariantPrices();
    }

    [RelayCommand]
    private void AddVariantValue()
    {
        if (!CanEditMetadata || VariantValues.Count >= 100) return;
        var draft = new ProductVariantValueDraft();
        draft.PropertyChanged += VariantDraftChanged;
        VariantValues.Add(draft);
        VariantMessage = "";
    }

    [RelayCommand]
    private void RemoveVariantValue(ProductVariantValueDraft value)
    {
        if (!CanEditMetadata || value is null) return;
        if (VariantCombinations.Any(x => x.ValueIds.Contains(value.Id)))
        {
            VariantMessage = "请先删除使用此属性值的组合。";
            return;
        }
        if (VariantValues.Remove(value)) value.PropertyChanged -= VariantDraftChanged;
        VariantMessage = "";
    }

    [RelayCommand]
    private void AddVariantCombination()
    {
        if (!CanEditMetadata || VariantCombinations.Count >= 200) return;
        var selected = VariantValues.Where(x => x.IsSelected).ToArray();
        if (selected.Any(x => x.StorageValues.Length > 1))
        {
            VariantMessage = "请先保存并重新打开商品，再从拆开的枚举选项中选择组合。";
            return;
        }
        if (selected.Length == 0 || selected.Any(x => string.IsNullOrWhiteSpace(x.Attribute) || string.IsNullOrWhiteSpace(x.Value))
            || selected.Select(x => x.Attribute.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != selected.Length)
        {
            VariantMessage = "请选择已填写的属性值，每个属性只能选一个值。";
            return;
        }
        var ids = selected.Select(x => x.Id).ToArray();
        if (VariantCombinations.Any(x => x.ValueIds.ToHashSet().SetEquals(ids)))
        {
            VariantMessage = "这个属性组合已存在。";
            return;
        }
        var draft = new ProductVariantCombinationDraft(ids);
        draft.PropertyChanged += VariantDraftChanged;
        VariantCombinations.Add(draft);
        foreach (var value in selected) value.IsSelected = false;
        VariantMessage = "";
        RefreshVariantPrices();
    }

    [RelayCommand]
    private void RemoveVariantCombination(ProductVariantCombinationDraft combination)
    {
        if (!CanEditMetadata || combination is null) return;
        if (VariantCombinations.Remove(combination)) combination.PropertyChanged -= VariantDraftChanged;
        VariantMessage = "";
    }

    private ShopVariantConfiguration BuildVariants()
    {
        decimal ParseAdjustment(string input)
        {
            if (!decimal.TryParse(input, out var amount))
                throw new ArgumentException("请填写有效的属性或组合加减价。");
            return amount;
        }
        var tiers = new List<ShopQuantityPrice>();
        foreach (var tier in QuantityPrices)
        {
            if (!int.TryParse(tier.MinimumQuantity, out var quantity) || quantity < 2
                || !decimal.TryParse(tier.UnitPrice, out var unitPrice) || unitPrice < 0)
                throw new ArgumentException("请填写有效的阶梯单价，起购数量须为大于 1 的整数。");
            tiers.Add(new(quantity, unitPrice));
        }
        var offer = ReadOffer(out var offerError);
        if (offerError is not null)
        {
            IsVariantEditorVisible = true;
            throw new ArgumentException(offerError);
        }
        var values = new List<ShopVariantValue>();
        foreach (var draft in VariantValues)
        {
            var options = draft.StorageValues;
            if (options.Length == 0)
                throw new ArgumentException("枚举属性至少需要一个选项。");
            if (options.Length > 1 && VariantCombinations.Any(combination => combination.ValueIds.Contains(draft.Id)))
                throw new ArgumentException("组合已使用此属性值，请保留该值并另加一行填写新选项。");
            var adjustment = ParseAdjustment(draft.Adjustment);
            for (var index = 0; index < options.Length; index++)
                values.Add(new(index == 0 ? draft.Id : draft.GetValueId(options[index]), draft.Attribute?.Trim() ?? "", options[index], adjustment,
                    draft.Kind, draft.Settings.DefinitionId, draft.Settings.Required, draft.Settings.Control, draft.ImageKey));
        }
        return new(
            values.ToArray(),
            VariantCombinations.Select(x => new ShopVariantCombination(x.ValueIds, ParseAdjustment(x.Adjustment))).ToArray(),
            tiers.ToArray(), offer, AllowsCoupons, AllowsComments, AllowsRatings,
            _promotionMetadata?.TrialMode, _promotionMetadata?.TrialTerms,
            _promotionMetadata?.HasPurchaseLottery, _promotionMetadata?.LotteryTerms);
    }
}
