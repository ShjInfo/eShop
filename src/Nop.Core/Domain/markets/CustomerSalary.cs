using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Nop.Core.Domain.Customers;

namespace Nop.Core.Domain.markets
{
  public  class CustomerSalary : BaseEntity
    {
        private ICollection<CustomerMoneySubTotal> _appliedCustomerMoneySubTotals;
        public virtual ICollection<CustomerMoneySubTotal> AppliedCustomerMoneySubTotals
        {
            get { return _appliedCustomerMoneySubTotals ?? (_appliedCustomerMoneySubTotals = new List<CustomerMoneySubTotal>()); }
            protected set { _appliedCustomerMoneySubTotals = value; }
        }
        public int CustomerId { get; set; }
        public Person Customer { get; set; }
        public DateTime SettleDateTime { get; set; }
        public DateTime? PayingDateTime { get; set; }
        #region
        public MoneyState State { get; set; }
        public string Name { get; set; }
      public decimal TotalValue { get; set; }
      public decimal Value { get; set; }
        public string Rem { get; set; }
        #endregion
    }
}
