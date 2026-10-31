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
        public partial class ShopTag : ShopAsset, ILocalizedEntity
        {
            /// <summary>
            /// Gets or sets the name
            /// </summary>
            public string Name { get; set; }

        }
    

}
