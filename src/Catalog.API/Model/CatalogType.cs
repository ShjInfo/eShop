using System.ComponentModel.DataAnnotations;

namespace eShop.Catalog.API.Model;

public class CatalogType
{
    public CatalogType(string type) {
        Type = type;
    }

    public int Id { get; set; }

    public int DisplayOrder { get; set; }

    public int? ParentId { get; set; }

    [Required]
    public string Type { get; set; }
}
