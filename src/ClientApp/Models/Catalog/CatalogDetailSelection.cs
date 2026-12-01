namespace eShop.ClientApp.Models.Catalog;

// Page-local choices travel from the preview to the shop page, never onto the catalog card.
public sealed class CatalogDetailSelection
{
    public Guid[] ValueIds { get; set; } = [];
}
