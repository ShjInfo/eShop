using Nop.Core.Domain.markets;
using Nop.Core.Domain.Orders;
using Nop.Core.Domain.Shops;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Nop.Core.Domain.Customers
{
   public class Customer:BaseEntity
    {
        private ICollection<CustomerRole> _CustomerRoles;
        private ICollection<Order> _orders;
        private ICollection<Money> _moneys;
        public int PersonId { get; set; }
        public int ShopId { get; set; }
        public virtual Person Person { get; set; }
        public virtual Shop Belong { get; set; }
        public virtual ICollection<CustomerRole> CustomerRoles {
            get { return _CustomerRoles ?? (_CustomerRoles = new List<CustomerRole>()); }
        }
         public virtual ICollection<Order> Orders {
            get { return _orders ?? (_orders = new List<Order>()); }
        }
        public virtual ICollection<Money> Moneys {
            get { return _moneys ?? (_moneys = new List<Money>()); }
        }
        public DateTime CreatedOnUtc { get; set; }
        public DateTime LastActivityDateUtc { get; set; }
    }
}
