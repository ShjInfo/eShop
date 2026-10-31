using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Nop.Core.Domain.Catalog;
using Nop.Core.Domain.Common;
using Nop.Core.Domain.Customers;
using Nop.Core.Domain.Discounts;
using Nop.Core.Domain.Localization;
using Nop.Core.Domain.Seo;
using Nop.Core.Domain.Stores;

namespace Nop.Core.Domain.Shops
{
    [Flags]
    public enum ShopState
    {
        None = 0,
        Registered = 1, //注册状态
        VipLevel1 = 1 << 1, //信誉级
        VipLevel2 = 2 << 1, //
        VipLevel3 = 3 << 1, //
        VipLevel4 = 4 << 1,//
        VipLevel5 = 5 << 1,//
        Warn1 = 6 << 1,//
        Warn2 = 7 << 1,//

        Volume1 = 1 << 4,//销售量
        Volume2 = 2 << 4,//
        Volume3 = 3 << 4,//

        Area1 = 1 << 6,//营业面积
        Area2 = 2 << 6,//
        Area3 = 3 << 6,//

        Employee1 = 1 << 8,//雇员人数
        Employee2 = 2 << 8,//
        Employee3 = 3 << 8,//

        Specialized = 1 << 10,//直销

        Fulltime = 1 << 11, //营业时间

        Club = 1 << 12,//价格策略,会员价
        OnePrice = 2 << 12,//
        WholeSale = 3 << 12,//批发

        Takeaway = 4 << 12,//外卖

        ForeignCompany = 1 << 16,//公司性质16开始占二位
        NativeCompany = 2 << 16,//
        JointVenture = 3 << 16,//


    }

    public enum ShopProperty
    {
        None,
        Foreign,
        Native,
        Joint
    }
    public enum ShopPriceTactic
    {
        None,
        Club,
        OnePrice,
        WholeSale,
        Takeaway
    }
    public enum ShopEmloyee
    {
        None,
        Small,
        Medium,
        Large
    }
    public enum ShopArea
    {
        None,
        Small,
        Medium,
        Large
    }
    public enum ShopVolume
    {
        None,
        Low,
        Medium,
        High
    }
    public enum VipLevel
    {
        None,
        VipLevel1,
        VipLevel2,
        VipLevel3,
        VipLevel4,
        VipLevel5,
        Warn1,
        Warn2,
    }
    public class Shop : BaseEntity, ILocalizedEntity,ISlugSupported
    {
        /// <summary>Stable cross-database identity for this platform shop.</summary>
        public Guid ShopInstanceKey { get; set; } = Guid.NewGuid();

        public string DatabaseName { get; set; }

        public string DatabaseServer { get; set; }

        public byte DatabaseProvisioningStatus { get; set; }

        public DateTime? DatabaseProvisionedOnUtc { get; set; }

        /// <summary>
        /// Gets or sets the store name
        /// </summary>
        public string Name { get; set; }

        public ShopState State { get; set; }
        
        public int OwnerId { get; set; }
        public Person Owner { get; set; }
      public bool IsDirectSelling
        {
            get { return (State & ShopState.Specialized) > 0; }
            set { State = value ? (State | ShopState.Specialized) : (State & ~ShopState.Specialized); }
        }
     //参与会员消费计划
     public bool JoinCustomerPartyMember
     {
         get { return (State & ShopState.Club) > 0; }
         set { State = value ? (State | ShopState.Club) : (State & ~ShopState.Club); }
     }
      public bool IsRegistered
      {
          get { return (State & ShopState.Registered) > 0; }
          set { State = value ? (State | ShopState.Registered) : (State & ~ShopState.Registered); }
      }
        public int ShopCategoryId { get; set; }
        public virtual ShopCategory Category { get; set; }

        private ICollection<Customer> _customers;
        public virtual ICollection<Customer> Customers
        {
            get { return _customers ?? (_customers = new List<Customer>()); }
            protected set { _customers = value; }
        }
     public virtual Customer ShopOwner {
            get {
                return Customers.FirstOrDefault(x => x.CustomerRoles.Any(y => y.SystemName == "ShopAdministrators"));
            }
        }
     public int? StorageId { get; set; }
     public ShopStorage Storage { get; set; }
     public string ShortDescription { get; set; }
     public string FullDescription { get; set; }
      private ICollection<ShopTag> _shopTags;
     
     /// <summary>
     /// Gets or sets the shop tags
     /// </summary>
     public virtual ICollection<ShopTag> ShopTags
     {
         get { return _shopTags ?? (_shopTags = new List<ShopTag>()); }
         protected set { _shopTags = value; }
     }
     private ICollection<Product> _products;
        public virtual ICollection<Product> Products
        {
            get { return _products ?? (_products = new List<Product>()); }
            protected set { _products = value; }
        }
        private ICollection<Discount> _discounts;
    

     public virtual ICollection<Discount> Discounts
        {
            get { return _discounts ?? (_discounts = new List<Discount>()); }
            protected set { _discounts = value; }
        }
        /// <summary>
        /// Gets or sets the store URL
        /// </summary>
        public string Url { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether SSL is enabled
        /// </summary>
        public bool SslEnabled { get; set; }

        /// <summary>
        /// Gets or sets the store secure URL (HTTPS)
        /// </summary>
        public string SecureUrl { get; set; }

        /// <summary>
        /// Gets or sets the comma separated list of possible HTTP_HOST values
        /// </summary>
        public string Hosts { get; set; }

     public int AddressId { get; set; }
     public virtual Address Address { get; set; }
    }
}
