using System;
using System.Collections.Generic;
using Nop.Core.Domain.Discounts;
using Nop.Core.Domain.Localization;
using Nop.Core.Domain.Media;
using Nop.Core.Domain.Security;
using Nop.Core.Domain.Seo;
using Nop.Core.Domain.Shops;
using Nop.Core.Domain.Stores;

namespace Nop.Core.Domain.Catalog
{
    /// <summary>
    /// Represents a category
    /// </summary>
    public partial class Category : ShopAsset,ITreeBase, ILocalizedEntity, ISlugSupported, IAclSupported, IStoreMappingSupported
    {
        /// <summary>Stable identity used when this category is synchronized to an isolated shop database.</summary>
        public Guid CategoryKey { get; set; } = Guid.NewGuid();

        private ICollection<Discount> _appliedDiscounts;

        public bool IsSame(Category other)
        {
            return this.Name.Equals(other.Name) && this.ParentCategoryId == other.ParentCategoryId;
        }
        public int? VisitedFreq { get; set; }

        public bool IsPlatformTemplate { get; set; }

        public Guid? TemplateKey { get; set; }

        public Guid? SourceTemplateKey { get; set; }

        public int TemplateVersion { get; set; }

        public int? SourceTemplateVersion { get; set; }

        public void MarkAsPlatformTemplate()
        {
            if (ShopId.HasValue)
                throw new InvalidOperationException("A platform category template cannot belong to a shop.");

            IsPlatformTemplate = true;
            TemplateKey = TemplateKey ?? Guid.NewGuid();
            TemplateVersion = Math.Max(TemplateVersion, 1);
            SourceTemplateKey = null;
            SourceTemplateVersion = null;
        }

        public void MarkAsShopCopy(int shopId, Guid sourceTemplateKey, int sourceTemplateVersion)
        {
            if (shopId <= 0)
                throw new ArgumentOutOfRangeException(nameof(shopId));
            if (sourceTemplateKey == Guid.Empty)
                throw new ArgumentException("A source template key is required.", nameof(sourceTemplateKey));
            if (sourceTemplateVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(sourceTemplateVersion));

            ShopId = shopId;
            IsPlatformTemplate = false;
            TemplateKey = null;
            TemplateVersion = 1;
            SourceTemplateKey = sourceTemplateKey;
            SourceTemplateVersion = sourceTemplateVersion;
        }

        /// <summary>
        /// Gets or sets the name
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Gets or sets the description
        /// </summary>
        public string Description { get; set; }

        /// <summary>
        /// Gets or sets a value of used category template identifier
        /// </summary>
        public int? CategoryTemplateId { get; set; }

        /// <summary>
        /// Gets or sets the meta keywords
        /// </summary>
        public string MetaKeywords { get; set; }

        /// <summary>
        /// Gets or sets the meta description
        /// </summary>
        public string MetaDescription { get; set; }

        /// <summary>
        /// Gets or sets the meta title
        /// </summary>
        public string MetaTitle { get; set; }

        /// <summary>
        /// Gets or sets the parent category identifier
        /// </summary>
        public int? ParentCategoryId { get; set; }

        /// <summary>
        /// Gets or sets the picture identifier
        /// </summary;;>
        public int? PictureId { get; set; }

        /// <summary>
        /// Gets or sets the page size
        /// </summary>
        public int PageSize { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether customers can select the page size
        /// </summary>
        public bool AllowCustomersToSelectPageSize { get; set; }

        /// <summary>
        /// Gets or sets the available customer selectable page size options
        /// </summary>
        public string PageSizeOptions { get; set; }

        /// <summary>
        /// Gets or sets the available price ranges
        /// </summary>
        public string PriceRanges { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether to show the category on home page
        /// </summary>
        public bool ShowOnHomePage { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether to include this category in the top menu
        /// </summary>
        public bool IncludeInTopMenu { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this category has discounts applied
        /// <remarks>The same as if we run category.AppliedDiscounts.Count > 0
        /// We use this property for performance optimization:
        /// if this property is set to false, then we do not need to load Applied Discounts navifation property
        /// </remarks>
        /// </summary>
        public bool HasDiscountsApplied { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the entity is subject to ACL
        /// </summary>
        public bool SubjectToAcl { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the entity is limited/restricted to certain stores
        /// </summary>
        public bool LimitedToStores { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the entity is published
        /// </summary>
        public bool Published { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the entity has been deleted
        /// </summary>
        public bool Deleted { get; set; }

        /// <summary>
        /// Gets or sets the display order
        /// </summary>
        public int DisplayOrder { get; set; }

        /// <summary>
        /// Gets or sets the date and time of instance creation
        /// </summary>
        public DateTime CreatedOnUtc { get; set; }

        /// <summary>
        /// Gets or sets the date and time of instance update
        /// </summary>
        public DateTime UpdatedOnUtc { get; set; }
        public Picture Picture { get; set; }

        public Category ParentCategory { get; set; }
        public CategoryTemplate CategoryTemplate  {get;set;} 
        /// <summary>
        /// Gets or sets the collection of applied discounts
        /// </summary>
        public virtual ICollection<Discount> AppliedDiscounts
        {
            get { return _appliedDiscounts ?? (_appliedDiscounts = new List<Discount>()); }
            protected set { _appliedDiscounts = value; }
        }

        public ITreeBase Parent { get ; set ; }
    }
}
