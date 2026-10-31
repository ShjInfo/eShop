#nullable enable
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.ViewModels;

public partial class FilterConfigurationViewModel : ObservableObject
{
    private readonly IShopService _shopService;

    public ObservableCollection<FilterGroupConfiguration> Groups { get; } = new();
    public ObservableCollection<CheckoutAttributeConfiguration> CheckoutAttributes { get; } = new();
    public ObservableCollection<ProductAttributeConfiguration> ProductAttributes { get; } = new();
    public ObservableCollection<ProductCombinationConfiguration> ProductCombinations { get; } = new();
    [ObservableProperty] private string _productKeyText = string.Empty;
    [ObservableProperty] private ProductAttributeConfiguration? _selectedProductAttribute;
    [ObservableProperty] private ProductCombinationConfiguration? _selectedProductCombination;
    public bool HasProductSelection => Guid.TryParse(ProductKeyText, out _);
    [ObservableProperty] private CheckoutAttributeConfiguration? _selectedCheckoutAttribute;
    public bool HasCheckoutSelection => SelectedCheckoutAttribute is not null;
    partial void OnSelectedCheckoutAttributeChanged(CheckoutAttributeConfiguration? value) => OnPropertyChanged(nameof(HasCheckoutSelection));
    partial void OnProductKeyTextChanged(string value) => OnPropertyChanged(nameof(HasProductSelection));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private FilterGroupConfiguration? _selectedGroup;

    public bool HasSelection => SelectedGroup is not null;

    public FilterConfigurationViewModel(IShopService shopService) => _shopService = shopService;

    [RelayCommand]
    private async Task LoadAsync()
    {
        Groups.Clear();
        foreach (var group in await _shopService.GetFilterConfigurationAsync()) Groups.Add(group);
        SelectedGroup = Groups.FirstOrDefault();
        CheckoutAttributes.Clear();
        foreach (var attribute in await _shopService.GetCheckoutAttributesAsync()) CheckoutAttributes.Add(attribute);
        SelectedCheckoutAttribute = CheckoutAttributes.FirstOrDefault();
        OnPropertyChanged(nameof(HasCheckoutSelection));
    }

    [RelayCommand]
    private void AddGroup()
    {
        var group = new FilterGroupConfiguration { Name = "new-filter", Title = "新筛选组", DisplayOrder = Groups.Count + 1 };
        Groups.Add(group);
        SelectedGroup = group;
    }

    [RelayCommand]
    private async Task SaveGroupAsync()
    {
        if (SelectedGroup is null) return;
        SelectedGroup.Options ??= new();
        var saved = SelectedGroup.Id == 0
            ? await _shopService.CreateFilterGroupAsync(SelectedGroup)
            : await _shopService.UpdateFilterGroupAsync(SelectedGroup);
        var index = Groups.IndexOf(SelectedGroup);
        if (index >= 0) Groups[index] = saved;
        SelectedGroup = saved;
    }

    [RelayCommand]
    private async Task DeleteGroupAsync()
    {
        if (SelectedGroup is null) return;
        if (SelectedGroup.Id > 0) await _shopService.DeleteFilterGroupAsync(SelectedGroup.Id);
        Groups.Remove(SelectedGroup);
        SelectedGroup = Groups.FirstOrDefault();
    }

    [RelayCommand]
    private void AddOption()
    {
        if (SelectedGroup is null) return;
        SelectedGroup.Options.Add(new FilterOptionConfiguration { Value = "new-option", Label = "新选项", DisplayOrder = SelectedGroup.Options.Count + 1 });
        OnPropertyChanged(nameof(SelectedGroup));
    }

    [RelayCommand]
    private void DeleteOption(FilterOptionConfiguration option)
    {
        SelectedGroup?.Options.Remove(option);
        OnPropertyChanged(nameof(SelectedGroup));
    }

    [RelayCommand]
    private void AddCheckoutAttribute()
    {
        var attribute = new CheckoutAttributeConfiguration { Name = "new-checkout", TextPrompt = "结算选项", DisplayOrder = CheckoutAttributes.Count + 1 };
        CheckoutAttributes.Add(attribute); SelectedCheckoutAttribute = attribute;
    }

    [RelayCommand]
    private async Task SaveCheckoutAttributeAsync()
    {
        if (SelectedCheckoutAttribute is null) return;
        var saved = await _shopService.SaveCheckoutAttributeAsync(SelectedCheckoutAttribute);
        var index = CheckoutAttributes.IndexOf(SelectedCheckoutAttribute); if (index >= 0) CheckoutAttributes[index] = saved;
        SelectedCheckoutAttribute = saved;
    }

    [RelayCommand]
    private void AddCheckoutValue()
    {
        if (SelectedCheckoutAttribute is null) return;
        SelectedCheckoutAttribute.Values.Add(new CheckoutAttributeValueConfiguration { Name = "新选项", DisplayOrder = SelectedCheckoutAttribute.Values.Count + 1 });
        OnPropertyChanged(nameof(SelectedCheckoutAttribute));
    }

    [RelayCommand]
    private async Task LoadProductAttributesAsync()
    {
        if (!Guid.TryParse(ProductKeyText, out var key)) return;
        ProductAttributes.Clear(); foreach (var item in await _shopService.GetProductAttributesAsync(key)) ProductAttributes.Add(item);
        ProductCombinations.Clear(); foreach (var item in await _shopService.GetProductCombinationsAsync(key)) ProductCombinations.Add(item);
        SelectedProductAttribute = ProductAttributes.FirstOrDefault(); SelectedProductCombination = ProductCombinations.FirstOrDefault();
    }
    [RelayCommand]
    private void AddProductAttribute()
    {
        if (!Guid.TryParse(ProductKeyText, out var key)) return;
        var item = new ProductAttributeConfiguration { ProductKey = key, Name = "新属性", DisplayOrder = ProductAttributes.Count + 1 }; ProductAttributes.Add(item); SelectedProductAttribute = item;
    }
    [RelayCommand]
    private void AddProductAttributeValue()
    {
        if (SelectedProductAttribute is null) return;
        SelectedProductAttribute.Values.Add(new ProductAttributeValueConfiguration { Name = "新属性值", DisplayOrder = SelectedProductAttribute.Values.Count + 1 }); OnPropertyChanged(nameof(SelectedProductAttribute));
    }
    [RelayCommand]
    private async Task SaveProductAttributeAsync()
    {
        if (SelectedProductAttribute is null) return;
        var saved = await _shopService.SaveProductAttributeAsync(SelectedProductAttribute); var index = ProductAttributes.IndexOf(SelectedProductAttribute); if (index >= 0) ProductAttributes[index] = saved; SelectedProductAttribute = saved;
    }
    [RelayCommand]
    private void AddProductCombination()
    {
        if (!Guid.TryParse(ProductKeyText, out var key)) return;
        var item = new ProductCombinationConfiguration { ProductKey = key, AttributesJson = "{}" }; ProductCombinations.Add(item); SelectedProductCombination = item;
    }
    [RelayCommand]
    private async Task SaveProductCombinationAsync()
    {
        if (SelectedProductCombination is null) return;
        var saved = await _shopService.SaveProductCombinationAsync(SelectedProductCombination); var index = ProductCombinations.IndexOf(SelectedProductCombination); if (index >= 0) ProductCombinations[index] = saved; SelectedProductCombination = saved;
    }
    [RelayCommand]
    private async Task DeleteProductCombinationAsync()
    {
        if (SelectedProductCombination is null) return; if (SelectedProductCombination.Id > 0) await _shopService.DeleteProductCombinationAsync(SelectedProductCombination.Id); ProductCombinations.Remove(SelectedProductCombination); SelectedProductCombination = ProductCombinations.FirstOrDefault();
    }
}
