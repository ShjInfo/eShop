using System.Globalization;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.ViewModels;

public partial class ShopWorkspaceViewModel
{
    [ObservableProperty] private StoreAttributeDefinition[] _attributeDefinitions = [];
    [ObservableProperty] private StoreAttributeDefinition _selectedAttributeDefinition;
    [ObservableProperty] private string _attributeDefinitionMessage = "";

    [RelayCommand]
    private Task ReloadAttributeDefinitionsAsync() => RunAsync(LoadAttributeDefinitionsAsync);

    private async Task LoadAttributeDefinitionsAsync(CancellationToken ct)
    {
        if (!CanManage || !IsEditing) return;
        var shopId = CurrentShop.Id;
        AttributeDefinitionMessage = "";
        try
        {
            var definitions = await service.GetAttributeDefinitionsAsync(shopId, ct);
            ct.ThrowIfCancellationRequested();
            if (CurrentShop?.Id == shopId && IsEditing) AttributeDefinitions = definitions;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { AttributeDefinitionMessage = $"本店属性加载失败：{ex.Message}"; }
    }

    [RelayCommand]
    private void AttachAttributeDefinition()
    {
        if (!CanEditMetadata || SelectedAttributeDefinition is not { } definition) return;
        if (VariantValues.Any(value => value.Settings.DefinitionId == definition.Id
            || string.Equals(value.Attribute?.Trim(), definition.Name, StringComparison.OrdinalIgnoreCase)))
        {
            AttributeDefinitionMessage = "当前商品已有此属性或同名属性。";
            return;
        }
        var options = definition.Values.Split('；', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (VariantValues.Count + options.Length > 100)
        {
            AttributeDefinitionMessage = "每件商品最多保存 100 个属性值。";
            return;
        }
        var settings = new ProductAttributeSettings { DefinitionId = definition.Id };
        foreach (var option in options)
        {
            var value = definition.Kind == 1 && decimal.TryParse(option, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? number.ToString(CultureInfo.CurrentCulture) : option;
            AddLinkedValue(definition.Name, definition.Kind, settings, value);
        }
        SelectedAttributeDefinition = null;
        AttributeDefinitionMessage = "";
    }

    [RelayCommand]
    private void AddLinkedAttributeValue(ProductVariantValueDraft source)
    {
        if (!CanEditMetadata || source?.IsLinked != true || VariantValues.Count >= 100) return;
        if (source.IsBoolean && VariantValues.Count(value => value.Settings == source.Settings) >= 2) return;
        var value = source.IsBoolean ? (source.BooleanValue ? "false" : "true") : "";
        AddLinkedValue(source.Attribute, source.Kind, source.Settings, value);
    }

    private void AddLinkedValue(string name, int kind, ProductAttributeSettings settings, string value)
    {
        var draft = new ProductVariantValueDraft { Attribute = name, Kind = kind, Value = value, Settings = settings };
        draft.PropertyChanged += VariantDraftChanged;
        VariantValues.Add(draft);
    }
}
