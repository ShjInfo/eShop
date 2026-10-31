

using Nop.Core.Domain.Customers;
using Nop.Core.Domain.Shops;

namespace Nop.Core.Domain.Catalog
{
    /// <summary>
    /// Represents a product review helpfulness
    /// </summary>
    public partial class ProductReviewHelpfulness : BaseEntity
    {
        /// <summary>
        /// Gets or sets the product review identifier
        /// </summary>
        public int ProductReviewId { get; set; }

        /// <summary>
        /// A value indicating whether a review a helpful
        /// </summary>
        public bool WasHelpful { get; set; }

        /// <summary>
        /// Gets or sets the customer identifier
        /// </summary>
        public int PersonId { get; set; }

        /// <summary>
        /// Gets the product
        /// </summary>
        public virtual ProductReview ProductReview { get; set; }
        public virtual Person Person { get; set; }
    }
    // public partial class GoodsReviewHelpfulness : BaseEntity
    //{
    //    /// <summary>
    //    /// Gets or sets the product review identifier
    //    /// </summary>
    //    public int GoodsReviewId { get; set; }

    //    /// <summary>
    //    /// A value indicating whether a review a helpful
    //    /// </summary>
    //    public bool WasHelpful { get; set; }

    //    /// <summary>
    //    /// Gets or sets the customer identifier
    //    /// </summary>
    //    public int PersonId { get; set; }

    //    /// <summary>
    //    /// Gets the product
    //    /// </summary>
    //    public virtual GoodsReview GoodsReview { get; set; }
    //}
}
