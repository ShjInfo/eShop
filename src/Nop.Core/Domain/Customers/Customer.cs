using Nop.Core.Domain.Common;
using Nop.Core.Domain.Orders;
using Nop.Core.Domain.Shops;
using System;
using System.Collections.Generic;

namespace Nop.Core.Domain.Customers
{
    public class Customer:ShopAsset
    {
        private ICollection<CustomerRole> _CustomerRoles;
        private ICollection<Order> _orders;
        private ICollection<Customer> _Children;
        private ICollection<RewardPointsHistory> _rewardPointsHistory;
        private ICollection<ShoppingCartItem> _shoppingCartItems;

       // private ICollection<ReturnRequest> _returnRequests;
        public int PersonId { get; set; }
        //public int ShopId { get; set; }
        public virtual Person Person { get; set; }
        public bool IsGuest { get {
                foreach (var role in CustomerRoles) {
                    if (role.SystemName =="Guests")
                        return true;
                }
                return false;
            } }
        public ICollection<Address> Addresses {
            get {
                return Person.Addresses;
            }
        }
        public Address ShippingAddress {
            get {
                return Person.ShippingAddress;
            }
            set {
                Person.ShippingAddress = value;
            }
        }
         public Address BillingAddress
        {
            get {
                return Person.BillingAddress;
            }
            set {
                Person.BillingAddress = value;
            }
        }
        public bool IsTaxExempt {
            get {
                return Person.IsTaxExempt;
            }
            set {
                Person.IsTaxExempt = value;
            }
        }
        public string Email {
            get {
                return Person.Email;
            }
            set {
                Person.Email = value;
            }
        }
        public string Username {
            get {
                return Person.Username;
            }
            set {
                Person.Username = value;
            }
        }
        public Guid CustomerGuid {
            get {
                return Person.PersonGuid;
            }
            set {
                Person.PersonGuid = value;
            }
        }
        public string BankName {
            get {
                return Person.BankName;
            }
            set {
                Person.BankName = value;
            }
        }
        public string BankUserName
        {
            get {
                return Person.BankUserName;
            }
            set {
                Person.BankUserName = value;
            }
        }
         public string BankIcNumber
        {
            get {
                return Person.BankIcNumber;
            }
            set {
                Person.BankIcNumber = value;
            }
        }
        //public virtual Shop BelongShop { get; set; }

         /// <summary>
        /// Gets or sets the admin comment
        /// </summary>
        public string AdminComment { get; set; }

       

        /// <summary>
        /// Gets or sets a value indicating whether this customer has some products in the shopping cart
        /// <remarks>The same as if we run this.ShoppingCartItems.Count > 0
        /// We use this property for performance optimization:
        /// if this property is set to false, then we do not need to load "ShoppingCartItems" navifation property for each page load
        /// It's used only in a couple of places in the presenation layer
        /// </remarks>
        /// </summary>
        public bool HasShoppingCartItems { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the customer is active
        /// </summary>
        public bool Active { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the customer has been deleted
        /// </summary>
        public bool Deleted { get; set; }

        public Rank RankEnum { get; set; }
        public int? FirstChildId { get; set; }
        public int? TjCustomerId { get; set; }
        public int? BrotherId { get; set; }
       // public ITreeBase Parent { get; set; }
        /// <summary>
        /// Gets or sets a value indicating whether the customer is tax exempt
        /// </summary>


        /// <summary>
        /// Gets or sets the affiliate identifier
        /// </summary>
        public int? AffiliateId { get; set; }
        
        /// <summary>
        /// Gets or sets the vendor identifier with which this customer is associated (maganer)
        /// </summary>
        public int? VendorId { get; set; }
        public DateTime CreatedOnUtc { get; set; }
        public DateTime? LastActivityDateUtc { get; set; }

        public Customer Parent { get; set; }
        public Customer Brother { get; set; }
        public Customer Vendor { get; set; }
        public Customer Affiliate { get; set; }

        public Customer FirstChild { get; set; }
        public virtual ICollection<Customer> Children { get {
            return _Children??(_Children=new List<Customer>());
            }
        }
        public virtual ICollection<CustomerRole> CustomerRoles {
            get { return _CustomerRoles ?? (_CustomerRoles = new List<CustomerRole>()); }
        }
         public virtual ICollection<Order> Orders {
            get { return _orders ?? (_orders = new List<Order>()); }
        }
      
         public virtual ICollection<RewardPointsHistory> RewardPointsHistory
        {
            get { return _rewardPointsHistory ?? (_rewardPointsHistory = new List<RewardPointsHistory>()); }
            protected set { _rewardPointsHistory = value; }            
        }
        // public virtual ICollection<ReturnRequest> ReturnRequests
        //{
        //    get { return _returnRequests ?? (_returnRequests = new List<ReturnRequest>()); }
        //    protected set { _returnRequests = value; }            
        //}
         public virtual ICollection<ShoppingCartItem> ShoppingCartItems
        {
            get { return _shoppingCartItems ?? (_shoppingCartItems = new List<ShoppingCartItem>()); }
            protected set { _shoppingCartItems = value; }            
        }

        public long SelfPv { get; set; }
        public long Pv { get; set; }
        public DateTime PvUpdateTm { get; set; }
        public decimal? SalesVal { get; set; } 
        
    }
}
