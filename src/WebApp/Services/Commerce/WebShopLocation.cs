namespace eShop.WebApp.Services.Commerce;

public sealed record WebShopLocation(Guid ApplicationId, string Location, double? Latitude, double? Longitude, long Revision);
