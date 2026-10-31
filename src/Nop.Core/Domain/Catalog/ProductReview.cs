using System;
using System.Collections.Generic;
using Nop.Core.Domain.Customers;

namespace Nop.Core.Domain.Catalog
{
    /// <summary>
    /// Represents a product review
    /// </summary>
    public partial class ProductReview : BaseEntity
    {
        private ICollection<ProductReviewHelpfulness> _productReviewHelpfulnessEntries;

        /// <summary>
        /// Gets or sets the customer identifier
        /// </summary>
        public int PersonId { get; set; }

        /// <summary>
        /// Gets or sets the product identifier
        /// </summary>
        public int ProductId { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the content is approved
        /// </summary>
        public bool IsApproved { get; set; }

        /// <summary>
        /// Gets or sets the title
        /// </summary>
        public string Title { get; set; }

        /// <summary>
        /// Gets or sets the review text
        /// </summary>
        public string ReviewText { get; set; }

        /// <summary>
        /// Review rating
        /// </summary>
        public int Rating { get; set; }

        /// <summary>
        /// Review helpful votes total
        /// </summary>
        public int HelpfulYesTotal { get; set; }

        /// <summary>
        /// Review not helpful votes total
        /// </summary>
        public int HelpfulNoTotal { get; set; }

        /// <summary>
        /// Gets or sets the date and time of instance creation
        /// </summary>
        public DateTime CreatedOnUtc { get; set; }

        /// <summary>
        /// Gets or sets the product
        /// </summary>
        public virtual Person Person { get; set; }

        /// <summary>
        /// Gets the product
        /// </summary>
        public virtual Product Product { get; set; }

        /// <summary>
        /// Gets the entries of product review helpfulness
        /// </summary>
        public virtual ICollection<ProductReviewHelpfulness> ProductReviewHelpfulnessEntries
        {
            get { return _productReviewHelpfulnessEntries ?? (_productReviewHelpfulnessEntries = new List<ProductReviewHelpfulness>()); }
            protected set { _productReviewHelpfulnessEntries = value; }
        }
    }
    // public partial class GoodsReview : BaseEntity
    //{
    //    private ICollection<GoodsReviewHelpfulness> _goodsReviewHelpfulnessEntries;

    //    /// <summary>
    //    /// Gets or sets the customer identifier
    //    /// </summary>
    //    public int PersonId { get; set; }

    //    /// <summary>
    //    /// Gets or sets the product identifier
    //    /// </summary>
    //    public int GoodsId { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the content is approved
    //    /// </summary>
    //    public bool IsApproved { get; set; }

    //    /// <summary>
    //    /// Gets or sets the title
    //    /// </summary>
    //    public string Title { get; set; }

    //    /// <summary>
    //    /// Gets or sets the review text
    //    /// </summary>
    //    public string ReviewText { get; set; }

    //    /// <summary>
    //    /// Review rating
    //    /// </summary>
    //    public int Rating { get; set; }

    //    /// <summary>
    //    /// Review helpful votes total
    //    /// </summary>
    //    public int HelpfulYesTotal { get; set; }

    //    /// <summary>
    //    /// Review not helpful votes total
    //    /// </summary>
    //    public int HelpfulNoTotal { get; set; }

    //    /// <summary>
    //    /// Gets or sets the date and time of instance creation
    //    /// </summary>
    //    public DateTime CreatedOnUtc { get; set; }

    //    /// <summary>
    //    /// Gets or sets the product
    //    /// </summary>
    //    public virtual Person Person { get; set; }

    //    /// <summary>
    //    /// Gets the product
    //    /// </summary>
    //    public virtual Goods Goods { get; set; }

    //    /// <summary>
    //    /// Gets the entries of product review helpfulness
    //    /// </summary>
    //    public virtual ICollection<GoodsReviewHelpfulness> GoodsReviewHelpfulnessEntries
    //    {
    //        get { return _goodsReviewHelpfulnessEntries ?? (_goodsReviewHelpfulnessEntries = new List<GoodsReviewHelpfulness>()); }
    //        protected set { _goodsReviewHelpfulnessEntries = value; }
    //    }
    //}
}
