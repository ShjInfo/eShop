namespace eShop.Identity.API.Models;
public sealed class CustomerAddress
{
    public Guid Id { get; set; }
    public string CustomerId { get; set; } = "";
    public string Name { get; set; } = "";
    public string RecipientName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Street { get; set; } = "";
    public string City { get; set; } = "";
    public string County { get; set; } = "";
    public string State { get; set; } = "";
    public string ZipCode { get; set; } = "";
    public string Country { get; set; } = "";
    public bool IsDefault { get; set; }
}
