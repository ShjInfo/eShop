using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Nop.Core.Domain.Shops
{
    public  partial class ShopAsset : BaseEntity,IShopMappingSupported
    {
        public int? ShopId { get; set; }
        public Shop Shop { get; set; }
    }
}
