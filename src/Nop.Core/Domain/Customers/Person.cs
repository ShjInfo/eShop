using System;
using System.Collections.Generic;
using System.ComponentModel;
using Nop.Core.Domain.Common;
using Nop.Core.Domain.markets;
using Nop.Core.Domain.Orders;
using Nop.Core.Domain.Shops;

namespace Nop.Core.Domain.Customers
{
    //public enum Rank
    //{
    //    [Description("普通会员")]
    //    None = 0,
    //    [Description("银卡")]
    //    Silver,
    //    [Description("金卡")]
    //    Gold,
    //    [Description("钻卡")]
    //    Newclear,
    //    [Description("一级经销商")]
    //    OneStage,
    //    [Description("二级经销商")]
    //    TwoStage,
    //    [Description("三级经销商")]
    //    ThreeStage,
    //}
    public enum Rank
    {
        [Description("普通会员")]
        None = 0,
        [Description("银卡")]
        Silver,
        [Description("金卡")]
        Gold,
        [Description("钻卡")]
        Newclear,
        [Description("区域代理")]
        OneStage,
        [Description("地级代理")]
        TwoStage,
        [Description("省级代理")]
        ThreeStage,
        [Description("中心店")]
        CenterStore,
        [Description("旗舰店")]
        Flagships
    }
    /// <summary>
    /// Represents a customer
    /// </summary>
    public class Person : BaseEntity
    {
        private ICollection<ExternalAuthenticationRecord> _externalAuthenticationRecords;
      
        private ICollection<Address> _addresses;
        private ICollection<Customer> _customers;
        private ICollection<Order> _orders;
        private ICollection<CustomerRole> _customerRoles;
        private ICollection<Shop> _shops;
        private ICollection<Money> _moneys;
        private ICollection<ShoppingCartItem> _shoppingCartItems;
        /// <summary>
        /// Ctor
        /// </summary>
        public Person()
        {
            //PersonGuid = Guid.NewGuid();
            //PasswordFormat = PasswordFormat.Clear;
        }

        

        //public int BelongShopId
        //{
        //    get {  return ShopId.HasValue?ShopId.Value:0;}
        //}
        public string PasswordStage2 { get; set; }
        public string PasswordSalt2 { get; set; }
        public string PasswordStage3 { get; set; }
        public string PasswordSalt3 { get; set; }
        /// <summary>
        /// Gets or sets the customer Guid
        /// </summary>
        public Guid PersonGuid { get; set; }

        /// <summary>
        /// Gets or sets the username
        /// </summary>
        public string Username { get; set; }
        /// <summary>
        /// Gets or sets the email
        /// </summary>
        public string Email { get; set; }
        /// <summary>
        /// Gets or sets the password
        /// </summary>
        public string Password { get; set; }

        /// <summary>
        /// Gets or sets the password format
        /// </summary>
        public int PasswordFormatId { get; set; }
        /// <summary>
        /// Gets or sets the password format
        /// </summary>
        public PasswordFormat PasswordFormat
        {
            get { return (PasswordFormat)PasswordFormatId; }
            set { PasswordFormatId = (int)value; }
        }
        
        /// <summary>
        /// Gets or sets the password salt
        /// </summary>
        public string PasswordSalt { get; set; }

        public string BankUserName { get; set; }
        public string BankName { get; set; }
        public string BankIcNumber { get; set; }
        public string BankAddr { get; set; }
        public string IdCardNumber { get; set; }

        /// <summary>
        /// Gets or sets the admin comment
        /// </summary>
        public string AdminComment { get; set; }

        public bool IsTaxExempt { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the customer is active
        /// </summary>
        public bool Active { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the customer has been deleted
        /// </summary>
        public bool Deleted { get; set; }

        public int Star { get; set; }
        public Rank RankEnum
        {
            get {
                return (Rank) Star;
            }
            set {
                Star =(int) value;
            }
        }
        public int? BillingAddress_Id { get; set; }
        public int? ShippingAddress_Id { get; set; }
        /// <summary>
        /// Gets or sets a value indicating whether the customer account is system
        /// </summary>
        public bool IsSystemAccount { get; set; }

        /// <summary>
        /// Gets or sets the customer system name
        /// </summary>
        public string SystemName { get; set; }

        /// <summary>
        /// Gets or sets the last IP address
        /// </summary>
        public string LastIpAddress { get; set; }

        /// <summary>
        /// Gets or sets the date and time of entity creation
        /// </summary>
        public DateTime CreatedOnUtc { get; set; }

        /// <summary>
        /// Gets or sets the date and time of last login
        /// </summary>
        public DateTime? LastLoginDateUtc { get; set; }

        /// <summary>
        /// Gets or sets the date and time of last activity
        /// </summary>
        public DateTime LastActivityDateUtc { get; set; }
        
        #region Navigation properties

        /// <summary>
        /// Gets or sets customer generated content
        /// </summary>
        public virtual ICollection<ExternalAuthenticationRecord> ExternalAuthenticationRecords
        {
            get { return _externalAuthenticationRecords ?? (_externalAuthenticationRecords = new List<ExternalAuthenticationRecord>()); }
            protected set { _externalAuthenticationRecords = value; }
        }

        /// <summary>
        /// Gets or sets shopping cart items
        /// </summary>
      

         public virtual ICollection<Customer> Customers
        {
            get { return _customers ?? (_customers = new List<Customer>()); }
            protected set { _customers = value; }            
        }
        //public virtual Customer ShopCustomer(int shopId) {
        //    foreach (var customer in Customers) {
        //        if (customer.ShopId == shopId)
        //            return customer;
        //    }
        //    return null;
        //}
         public virtual ICollection<Order> Orders
        {
            get { return _orders ?? (_orders = new List<Order>()); }
            protected set { _orders = value; }            
        }
        
        public virtual ICollection<CustomerRole> CustomerRoles
        {
            get { return _customerRoles ?? (_customerRoles = new List<CustomerRole>()); }
            protected set { _customerRoles = value; }
        }
          public virtual ICollection<Money> Moneys {
            get { return _moneys ?? (_moneys = new List<Money>()); }
        }
        public virtual ICollection<Shop> Shops {
            get { return _shops ?? (_shops = new List<Shop>()); }
            protected set { _shops = value; }
        }
        //public virtual ICollection<BlogComment> BlogComments {
        //    get { return _blogComments ?? (_blogComments = new List<BlogComment>()); }
        //    protected set { _blogComments = value; }
        //}
        public virtual ICollection<ShoppingCartItem> ShoppingCartItems
        {
            get {
                  _shoppingCartItems = _shoppingCartItems?? new List<ShoppingCartItem>();

            foreach (var c in Customers) {
                    foreach (var item in c.ShoppingCartItems)
                    {
                        if (!_shoppingCartItems.Contains(item))
                        {
                            _shoppingCartItems.Add(item);
                        }
                    }
            }
            return _shoppingCartItems;
        }
        }
        //public bool HasShoppingCartItems() {
        //             var  count = ShoppingCartItems.Count;
        //    return count > 0;

        //}
        /// <summary>
        /// Default billing address
        /// </summary>
        public virtual Address BillingAddress { get; set; }

        /// <summary>
        /// Default shipping address
        /// </summary>
        public virtual Address ShippingAddress { get; set; }

        /// <summary>
        /// Gets or sets customer addresses
        /// </summary>
        public virtual ICollection<Address> Addresses
        {
            get { return _addresses ?? (_addresses = new List<Address>()); }
            protected set { _addresses = value; }            
        }
        
        #endregion
    }

    public class CustomerRestfulWrapp : RestfulEntity
    {
        public Person WrappPerson { get; set; }
    }
   
}
