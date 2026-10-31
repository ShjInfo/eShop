using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Nop.Core.Domain.Localization;

namespace Nop.Core.Domain.Shops
{
    /// <summary>
        /// Represents a product tag
        /// </summary>
        public partial class ShopTag : BaseEntity, ILocalizedEntity
        {
            private ICollection<Shop> _shops;

            /// <summary>
            /// Gets or sets the name
            /// </summary>
            public string Name { get; set; }

            /// <summary>
            /// Gets or sets the products
            /// </summary>
            public virtual ICollection<Shop> Shops
            {
                get { return _shops ?? (_shops = new List<Shop>()); }
                protected set { _shops = value; }
            }
        }
    

}
