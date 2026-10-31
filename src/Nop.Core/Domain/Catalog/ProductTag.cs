using System.Collections.Generic;
using Nop.Core.Domain.Localization;

namespace Nop.Core.Domain.Catalog
{
    /// <summary>
    /// Represents a product tag
    /// </summary>
    public partial class ProductTag : BaseEntity, ILocalizedEntity
    {
        private ICollection<Product> _products;

        /// <summary>
        /// Gets or sets the name
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Gets or sets the products
        /// </summary>
        public virtual ICollection<Product> Products
        {
            get { return _products ?? (_products = new List<Product>()); }
            protected set { _products = value; }
        }
    }
    //public partial class GoodsTag : BaseEntity, ILocalizedEntity
    //{
    //    private ICollection<Goods> _goods;

    //    /// <summary>
    //    /// Gets or sets the name
    //    /// </summary>
    //    public string Name { get; set; }

    //    /// <summary>
    //    /// Gets or sets the products
    //    /// </summary>
    //    public virtual ICollection<Goods> Goods
    //    {
    //        get { return _goods ?? (_goods = new List<Goods>()); }
    //        protected set { _goods = value; }
    //    }
    //}
}
