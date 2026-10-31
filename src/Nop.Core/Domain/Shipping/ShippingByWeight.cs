using Nop.Core.Domain.Directory;
using Nop.Core.Domain.Shops;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Nop.Core.Domain.Shipping
{
    public partial class ShippingByWeight : ShopAsset
    {
        public int CountryId { get; set; }

        public int StateProvinceId { get; set; }

        public string Zip { get; set; }
        public int ShippingMethodId { get; set; }

        public decimal From { get; set; }

        public decimal To { get; set; }

        public decimal AdditionalFixedCost { get; set; }

        public decimal PercentageRateOfSubtotal {get;set;}

        public decimal RatePerWeightUnit { get; set; } 

        public decimal LowerWeightLimit { get; set; }
        public virtual Country Country { get; set; }
        public virtual StateProvince StateProvince { get; set; }
        public virtual ShippingMethod ShippingMethod { get; set; }
    }
}
