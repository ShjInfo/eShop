namespace eShop.ClientApp.ViewModels;

public sealed record CatalogBackgroundOption(string Name, string Value);

public sealed record CurrencyOption(string Name, string Code, string Symbol);

public sealed record LanguageRegionOption(string Name, string Code);
