using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Nop.Core.Domain.Customers
{
    public class CustomerInfo : RestfulEntity
    {
        public string Username { get; set; }
        public string UserGuid { get; set; }
        public string Stage { get; set; }
        public string Phone { get; set; }
        public string Email { get; set; }
        public string MyPv { get; set; }
        public Decimal Balance { get; set; }
        public Decimal Income { get; set; }
        public Decimal Expenditure { get; set; }
        public Decimal MaxWithdraw { get; set; }
        public string RegisterAddress { get; set; }
        public string Birthday { get; set; }
    }
}
