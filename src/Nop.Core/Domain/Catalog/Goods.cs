using System;
using System.Collections.Generic;
using Nop.Core.Domain.Discounts;
using Nop.Core.Domain.Localization;
using Nop.Core.Domain.Security;
using Nop.Core.Domain.Seo;
using Nop.Core.Domain.Shops;
using Nop.Core.Domain.Stores;

namespace Nop.Core.Domain.Catalog
{
    /// <summary>
    /// Represents a product
    /// </summary>
    //public partial class Goods : BaseEntity, ILocalizedEntity, ISlugSupported, IAclSupported, IStoreMappingSupported
    //{
    //    private ICollection<GoodsCategory> _goodsCategories;
    //    private ICollection<GoodsManufacturer> _goodsManufacturers;
    //    private ICollection<GoodsPicture> _goodsPictures;
    //    private ICollection<GoodsReview> _goodsReviews;
    //    private ICollection<GoodsTag> _goodsTags;
    //    private ICollection<Product> _products;      
    //                   /// <summary>
    //    /// Gets or sets the product type identifier
    //    /// </summary>
    //    public int GoodsTypeId { get; set; }

    //    /// <summary>
    //    /// Gets or sets the parent product identifier. It's used to identify associated products (only with "grouped" products)
    //    /// </summary>
    //    public int ParentGroupedGoodsId { get; set; }

    //    /// <summary>
    //    /// Gets or sets the values indicating whether this product is visible in catalog or search results.
    //    /// It's used when this product is associated to some "grouped" one
    //    /// This way associated products could be accessed/added/etc only from a grouped product details page
    //    /// </summary>
    //    public bool VisibleIndividually { get; set; }

    //    /// <summary>
    //    /// Gets or sets the name
    //    /// </summary>
    //    public string Name { get; set; }

    //    /// <summary>
    //    /// Gets or sets the short description
    //    /// </summary>
    //    public string ShortDescription { get; set; }

    //    /// <summary>
    //    /// Gets or sets the full description
    //    /// </summary>
    //    public string FullDescription { get; set; }

    //    /// <summary>
    //    /// Gets or sets the admin comment
    //    /// </summary>
    //    public string AdminComment { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value of used product template identifier
    //    /// </summary>
    //    public int GoodsTemplateId { get; set; }

    //    /// <summary>
    //    /// Gets or sets the meta keywords
    //    /// </summary>
    //    public string MetaKeywords { get; set; }

    //    /// <summary>
    //    /// Gets or sets the meta description
    //    /// </summary>
    //    public string MetaDescription { get; set; }

    //    /// <summary>
    //    /// Gets or sets the meta title
    //    /// </summary>
    //    public string MetaTitle { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the product allows customer reviews
    //    /// </summary>
    //    public bool AllowPersonReviews { get; set; }

    //    /// <summary>
    //    /// Gets or sets the rating sum (approved reviews)
    //    /// </summary>
    //    public int ApprovedRatingSum { get; set; }

    //    /// <summary>
    //    /// Gets or sets the rating sum (not approved reviews)
    //    /// </summary>
    //    public int NotApprovedRatingSum { get; set; }

    //    /// <summary>
    //    /// Gets or sets the total rating votes (approved reviews)
    //    /// </summary>
    //    public int ApprovedTotalReviews { get; set; }

    //    /// <summary>
    //    /// Gets or sets the total rating votes (not approved reviews)
    //    /// </summary>
    //    public int NotApprovedTotalReviews { get; set; }

    //    /// <summary>
    //    /// Gets or sets the SKU
    //    /// </summary>
    //    public string Sku { get; set; }

    //    /// <summary>
    //    /// Gets or sets the manufacturer part number
    //    /// </summary>
    //    public string ManufacturerPartNumber { get; set; }

    //    /// <summary>
    //    /// Gets or sets the Global Trade Item Number (GTIN). These identifiers include UPC (in North America), EAN (in Europe), JAN (in Japan), and ISBN (for books).
    //    /// </summary>
    //    public string Gtin { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the product is gift card
    //    /// </summary>
    //    public bool IsGiftCard { get; set; }

    //    /// <summary>
    //    /// Gets or sets the gift card type identifier
    //    /// </summary>
    //    public int GiftCardTypeId { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the product is download
    //    /// </summary>
    //    public bool IsDownload { get; set; }

    //    /// <summary>
    //    /// Gets or sets the download identifier
    //    /// </summary>
    //    public int DownloadId { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether this downloadable product can be downloaded unlimited number of times
    //    /// </summary>
    //    public bool UnlimitedDownloads { get; set; }

    //    /// <summary>
    //    /// Gets or sets the maximum number of downloads
    //    /// </summary>
    //    public int MaxNumberOfDownloads { get; set; }

    //    /// <summary>
    //    /// Gets or sets the number of days during customers keeps access to the file.
    //    /// </summary>
    //    public int? DownloadExpirationDays { get; set; }

    //    /// <summary>
    //    /// Gets or sets the download activation type
    //    /// </summary>
    //    public int DownloadActivationTypeId { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the product has a sample download file
    //    /// </summary>
    //    public bool HasSampleDownload { get; set; }

    //    /// <summary>
    //    /// Gets or sets the sample download identifier
    //    /// </summary>
    //    public int SampleDownloadId { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the product has user agreement
    //    /// </summary>
    //    public bool HasUserAgreement { get; set; }

    //    /// <summary>
    //    /// Gets or sets the text of license agreement
    //    /// </summary>
    //    public string UserAgreementText { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the product is recurring
    //    /// </summary>
    //    public bool IsRecurring { get; set; }

    //    /// <summary>
    //    /// Gets or sets the cycle length
    //    /// </summary>
    //    public int RecurringCycleLength { get; set; }

    //    /// <summary>
    //    /// Gets or sets the cycle period
    //    /// </summary>
    //    public int RecurringCyclePeriodId { get; set; }

    //    /// <summary>
    //    /// Gets or sets the total cycles
    //    /// </summary>
    //    public int RecurringTotalCycles { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the entity is ship enabled
    //    /// </summary>
    //    public bool IsShipEnabled { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the entity is free shipping
    //    /// </summary>
    //    public bool IsFreeShipping { get; set; }

    //    /// <summary>
    //    /// Gets or sets the additional shipping charge
    //    /// </summary>
    //    public decimal AdditionalShippingCharge { get; set; }

    //    /// <summary>
    //    /// Gets or sets a delivery date identifier
    //    /// </summary>
    //    public int DeliveryDateId { get; set; }

    //     /// <summary>
    //    /// Gets or sets a value indicating whether the product is marked as tax exempt
    //    /// </summary>
    //    public bool IsTaxExempt { get; set; }

    //    /// <summary>
    //    /// Gets or sets the tax category identifier
    //    /// </summary>
    //    public int TaxCategoryId { get; set; }

    //           /// <summary>
    //    /// Gets or sets a value backorder mode identifier
    //    /// </summary>
    //    public int BackorderModeId { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether to back in stock subscriptions are allowed
    //    /// </summary>
    //    public bool AllowBackInStockSubscriptions { get; set; }

    //     /// <summary>
    //    /// Gets or sets a value indicating whether we allow adding to the cart/wishlist only attribute combinations that exist and have stock greater than zero.
    //    /// This option is used only when we have "manage inventory" set to "track inventory by product attributes"
    //    /// </summary>
    //    public bool AllowAddingOnlyExistingAttributeCombinations { get; set; }

        
    //    /// <summary>
    //    /// Gets or sets the weight
    //    /// </summary>
    //    public decimal Weight { get; set; }

    //    /// <summary>
    //    /// Gets or sets the length
    //    /// </summary>
    //    public decimal Length { get; set; }

    //    /// <summary>
    //    /// Gets or sets the width
    //    /// </summary>
    //    public decimal Width { get; set; }

    //    /// <summary>
    //    /// Gets or sets the height
    //    /// </summary>
    //    public decimal Height { get; set; }

       
    //    /// <summary>
    //    /// Gets or sets a display order.
    //    /// This value is used when sorting associated products (used with "grouped" products)
    //    /// This value is used when sorting home page products
    //    /// </summary>
    //    public int DisplayOrder { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the entity is published
    //    /// </summary>
    //    public bool Published { get; set; }

    //    /// <summary>
    //    /// Gets or sets a value indicating whether the entity has been deleted
    //    /// </summary>
    //    public bool Deleted { get; set; }

    //    /// <summary>
    //    /// Gets or sets the date and time of product creation
    //    /// </summary>
    //    public DateTime CreatedOnUtc { get; set; }

    //    /// <summary>
    //    /// Gets or sets the date and time of product update
    //    /// </summary>
    //    public DateTime UpdatedOnUtc { get; set; }






    //    /// <summary>
    //    /// Gets or sets the product type
    //    /// </summary>
    //    public ProductType GoodsType
    //    {
    //        get
    //        {
    //            return (ProductType)this.GoodsTypeId;
    //        }
    //        set
    //        {
    //            this.GoodsTypeId = (int)value;
    //        }
    //    }

    //    /// <summary>
    //    /// Gets or sets the backorder mode
    //    /// </summary>
    //    public BackorderMode BackorderMode
    //    {
    //        get
    //        {
    //            return (BackorderMode)this.BackorderModeId;
    //        }
    //        set
    //        {
    //            this.BackorderModeId = (int)value;
    //        }
    //    }

    //    /// <summary>
    //    /// Gets or sets the download activation type
    //    /// </summary>
    //    public DownloadActivationType DownloadActivationType
    //    {
    //        get
    //        {
    //            return (DownloadActivationType)this.DownloadActivationTypeId;
    //        }
    //        set
    //        {
    //            this.DownloadActivationTypeId = (int)value;
    //        }
    //    }

    //    /// <summary>
    //    /// Gets or sets the gift card type
    //    /// </summary>
    //    public GiftCardType GiftCardType
    //    {
    //        get
    //        {
    //            return (GiftCardType)this.GiftCardTypeId;
    //        }
    //        set
    //        {
    //            this.GiftCardTypeId = (int)value;
    //        }
    //    }
    //     public ICollection<Product> 
       
       
    //    /// <summary>
    //    /// Gets or sets the cycle period for recurring products
    //    /// </summary>
    //    public RecurringProductCyclePeriod RecurringCyclePeriod
    //    {
    //        get
    //        {
    //            return (RecurringProductCyclePeriod)this.RecurringCyclePeriodId;
    //        }
    //        set
    //        {
    //            this.RecurringCyclePeriodId = (int)value;
    //        }
    //    }




    //    /// <summary>
    //    /// Gets or sets the collection of ProductCategory
    //    /// </summary>
    //    public virtual ICollection<GoodsCategory> GoodsCategories
    //    {
    //        get { return _goodsCategories ?? (_goodsCategories = new List<GoodsCategory>()); }
    //        protected set { _goodsCategories = value; }
    //    }

    //    /// <summary>
    //    /// Gets or sets the collection of ProductManufacturer
    //    /// </summary>
    //    public virtual ICollection<GoodsManufacturer> ProductManufacturers
    //    {
    //        get { return _goodsManufacturers ?? (_goodsManufacturers = new List<GoodsManufacturer>()); }
    //        protected set { _goodsManufacturers = value; }
    //    }

    //    /// <summary>
    //    /// Gets or sets the collection of ProductPicture
    //    /// </summary>
    //    public virtual ICollection<GoodsPicture> ProductPictures
    //    {
    //        get { return _goodsPictures ?? (_goodsPictures = new List<GoodsPicture>()); }
    //        protected set { _goodsPictures = value; }
    //    }

    //    /// <summary>
    //    /// Gets or sets the collection of product reviews
    //    /// </summary>
    //    public virtual ICollection<ProductReview> ProductReviews
    //    {
    //        get { return _goodsReviews ?? (_goodsReviews = new List<ProductReview>()); }
    //        protected set { _goodsReviews = value; }
    //    }

    //    /// <summary>
    //    /// Gets or sets the product specification attribute
    //    /// </summary>
    //    public virtual ICollection<ProductSpecificationAttribute> ProductSpecificationAttributes
    //    {
    //        get { return _productSpecificationAttributes ?? (_productSpecificationAttributes = new List<ProductSpecificationAttribute>()); }
    //        protected set { _productSpecificationAttributes = value; }
    //    }

    //    /// <summary>
    //    /// Gets or sets the product tags
    //    /// </summary>
    //    public virtual ICollection<ProductTag> ProductTags
    //    {
    //        get { return _productTags ?? (_productTags = new List<ProductTag>()); }
    //        protected set { _productTags = value; }
    //    }

    //    /// <summary>
    //    /// Gets or sets the product attributes
    //    /// </summary>
    //    public virtual ICollection<ProductVariantAttribute> ProductVariantAttributes
    //    {
    //        get { return _productVariantAttributes ?? (_productVariantAttributes = new List<ProductVariantAttribute>()); }
    //        protected set { _productVariantAttributes = value; }
    //    }

    //    /// <summary>
    //    /// Gets or sets the product attribute combinations
    //    /// </summary>
    //    public virtual ICollection<ProductVariantAttributeCombination> ProductVariantAttributeCombinations
    //    {
    //        get { return _productVariantAttributeCombinations ?? (_productVariantAttributeCombinations = new List<ProductVariantAttributeCombination>()); }
    //        protected set { _productVariantAttributeCombinations = value; }
    //    }

    //    /// <summary>
    //    /// Gets or sets the tier prices
    //    /// </summary>
    //    public virtual ICollection<TierPrice> TierPrices
    //    {
    //        get { return _tierPrices ?? (_tierPrices = new List<TierPrice>()); }
    //        protected set { _tierPrices = value; }
    //    }

    //    /// <summary>
    //    /// Gets or sets the collection of applied discounts
    //    /// </summary>
    //    public virtual ICollection<Discount> AppliedDiscounts
    //    {
    //        get { return _appliedDiscounts ?? (_appliedDiscounts = new List<Discount>()); }
    //        protected set { _appliedDiscounts = value; }
    //    }
    //}

    //public class ShopProductWrapper : RestfulEntity
    //{
    //    public Product ProductWrapp { get; set; } 
    //}
    //public class RestfulShopProduct : RestfulEntity
    //{
    //    public string PictureUrl { get; set; }
    //    public string Name { get; set; }
    //    public decimal Price { get; set; }
    //    public int ShopId { get; set; }
    //}
}