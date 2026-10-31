namespace eShop.ClientApp.Models.Shops;

public sealed class FilterGroupConfiguration
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string ControlType { get; set; } = "checkbox";
    public int DisplayOrder { get; set; }
    public bool IsEnabled { get; set; }
    public List<FilterOptionConfiguration> Options { get; set; } = new();
}

public sealed class FilterOptionConfiguration
{
    public long Id { get; set; }
    public string Value { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
    public bool IsEnabled { get; set; }
}
