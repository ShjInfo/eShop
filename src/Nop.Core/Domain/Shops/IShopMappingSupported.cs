using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Nop.Core.Domain.Shops
{

    interface IShopMappingSupported
    {
         int? ShopId { get; set; }
         Shop Shop { get; set; }
    }
}
