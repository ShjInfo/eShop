namespace eShop.ClientApp.Models.Catalog;

public class CatalogType
{
    public int Id { get; set; }
    public int DisplayOrder { get; set; }
    public int? ParentId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string Path {get;set;}
    [System.Text.Json.Serialization.JsonIgnore] public string DisplayPath=>string.IsNullOrWhiteSpace(Path)?Type:Path;
    public string Type { get; set; }

    public override string ToString()
    {
        return Type;
    }
}
