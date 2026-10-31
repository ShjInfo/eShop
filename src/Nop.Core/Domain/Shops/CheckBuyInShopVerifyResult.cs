using Nop.Core.Domain.Customers;
using Nop.Core.Domain.Orders;

namespace Nop.Core.Domain.Shops
{
    public enum ResultCode
    {
        NotShopOwner = 0,
        NotThisShopOwner = 1,
        ShopNotRegister = 2,
        CustomerNotExists = 3,
        NoPhoneNumber = 4,
        ShouldPhoneCheck = 5,
        InputError = 6,
        OrderPlaced = 7,
        OrderSettled = 8,
        Others = 9
    }

    public class CheckBuyInShopVerifyResult : BaseEntity
    {
        public int resultCode { get; set; }
        public string authResult { get; set; }
      //    @addMsg as authResult,
        //    
        //    @customerId AS CustomerId
       public int? PersonId { get; set; }
        //    ,@shopId AS ShopId
        public int? ShopId { get; set; }
        public int OrderId { get; set; }
        //    ,@orderTotal AS OrderTotal
        public decimal? OrderTotal { get; set; }//    ,--当前账单总金额
        public Order Order { get; set; }
        public Shop Shop { get; set; }
        public Person Person { get; set; }
        // public bool Success { get; set; }//    @success AS Success//    ,--结果

        //    @paidCash AS PaidCash
        public decimal? PaidCash { get; set; }
        //    ,--付现金
        //    @shopTotal AS ShopTotal
        public decimal? ShopTotal { get; set; }
        //    ,--店铺总金额
        //    @customerTotal AS CustomerTotal  
        public decimal? CustomerTotal { get; set; }
        //    ,--客户总金额
        //    @paidAccount AS PaidAccount
        public decimal? PaidAccount { get; set; }
        //    ,--账支付
        //    @value AS Value--计划留存;
        public decimal? Value { get; set; }
    }
}