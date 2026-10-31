using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Nop.Core.Domain.Customers;

namespace Nop.Core.Domain.markets
{
    public enum MoneyState
    {
        [Description("未处理")]
        UnSettle,
        [Description("已处理")]
        Settled,
        [Description("已支付")]
        Payed,
        [Description("冻结")]
        Locked,
        [Description("消费")]
        Spend
    }
    public class CustomerMoneySubTotal : BaseEntity
    {
        private ICollection<Money> _appliedMoneys;
        public virtual ICollection<Money> AppliedMoneys
        {
            get { return _appliedMoneys ?? (_appliedMoneys = new List<Money>()); }
            protected set { _appliedMoneys = value; }
        }
        public int CustomerId { get; set; }
        public Person Customer { get; set; }
        public DateTime SettleDateTime { get; set; }
        #region
        public MoneyState State { get; set; }
        public string Name { get; set; }
        public decimal Value { get; set; }
        public string Rem { get; set; }
        public int? CustomerSalaryId { get; set; }

        public virtual CustomerSalary CustomerSalary { get; set; }

        #endregion
    }
}
