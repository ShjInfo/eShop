namespace eShop.StoreCommerce;

public sealed record RepeatPurchaseLine(long OrderLineId, string Name, int Quantity, decimal PreviousPrice,
    decimal? CurrentPrice, int? AvailableStock, string PreviousSpecification, string CurrentSpecification,
    DateOnly? PreviousDeliveryDate, DateOnly? CurrentDeliveryDate, string? Problem)
{
    public string? CurrentName { get; init; }
    public int? CartQuantityAfter { get; init; }
    public bool Selectable => Problem is null && CurrentPrice.HasValue;
}

public sealed record RepeatPurchasePreview(Guid OrderId, string OrderNumber, int ShopId, string ShopName,
    string PreviousCurrency, string Currency, string BusinessStatus, string BusinessHours, string Delivery,
    string? Confirmation, RepeatPurchaseLine[] Lines)
{
    public decimal? CartSubtotalAfter { get; init; }
    public bool CanAdd => !string.IsNullOrEmpty(Confirmation) && Lines.Any(line => line.Selectable);
}

public sealed record RepeatPurchaseConfirmation(string Confirmation);