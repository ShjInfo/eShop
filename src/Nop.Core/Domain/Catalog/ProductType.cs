using System.ComponentModel;

namespace Nop.Core.Domain.Catalog
{
    /// <summary>
    /// Represents a product type
    /// </summary>
    public enum ProductType
    {
        /// <summary>
        /// Simple product
        /// </summary>
        [Description("简单商品")]
        SimpleProduct = 5,
        /// <summary>
        /// Grouped product
        /// </summary>
        [Description("组合商品")]
        GroupedProduct = 10,

        [Description("品牌商品")]
        BrandProduct = 21,

        [Description("无CV商品")]
        NoneCVProduct = 23,
    }
}
