namespace Nop.Core.Domain.Shops
{
    /// <summary>
    /// Represents a store mapping record
    /// </summary>
    public partial class ShopMapping : ShopAsset
    {
        /// <summary>
        /// Gets or sets the entity identifier
        /// </summary>
        public int EntityId { get; set; }

        /// <summary>
        /// Gets or sets the entity name
        /// </summary>
        public string EntityName { get; set; }

    }
}
