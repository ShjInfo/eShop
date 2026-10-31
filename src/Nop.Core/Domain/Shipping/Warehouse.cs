using Nop.Core.Domain.Common;
using Nop.Core.Domain.Shops;

namespace Nop.Core.Domain.Shipping
{
    /// <summary>
    /// Represents a shipment
    /// </summary>
    public partial class Warehouse : ShopAsset
    {
        /// <summary>
        /// Gets or sets the warehouse name
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Gets or sets the address identifier of the warehouse
        /// </summary>
        public int? AddressId { get; set; }

        public virtual Address Address { get; set; }
    }
}