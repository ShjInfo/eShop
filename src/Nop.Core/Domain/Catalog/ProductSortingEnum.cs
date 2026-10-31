using System.ComponentModel;

namespace Nop.Core.Domain.Catalog
{
    /// <summary>
    /// Represents the product sorting
    /// </summary>
    public enum ProductSortingEnum
    {
        /// <summary>
        /// Position (display order)
        /// </summary>
        Position = 0,
        /// <summary>
        /// Name: A to Z
        /// </summary>
        NameAsc = 5,
        /// <summary>
        /// Name: Z to A
        /// </summary>
        NameDesc = 6,
        /// <summary>
        /// Price: Low to High
        /// </summary>
        PriceAsc = 10,
        /// <summary>
        /// Price: High to Low
        /// </summary>
        PriceDesc = 11,
        /// <summary>
        /// Product creation date
        /// </summary>
        CreatedOn = 15,
    }
    public enum ShopSortingEnum
    {
        /// <summary>
        /// Position (display order)
        /// </summary>
        [Description("位置")]
        Position = 0,
        /// <summary>
        /// Name: A to Z
        /// </summary>
         [Description("名称升序")]
        NameAsc = 5,
        /// <summary>
        /// Name: Z to A
        /// </summary>
         [Description("名称降序")]
         NameDesc = 6,
        /// <summary>
        /// Product creation date
        /// </summary>
        [Description("创建时间")]
        CreatedOn = 15,
    }
}