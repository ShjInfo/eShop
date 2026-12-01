using eShop.Shop.API;

namespace eShop.WebApp.Services.Operations;
public static partial class WebOperationCatalog
{
    private static WebOperationModule[] PointOfSaleModules(){
        string[] cashier=["Owner","Cashier"];
        WebOperationAction A<T>(string key,string title,string path,bool selected=false,string[]? fields=null,string[]? views=null)=>new(key,title,"api/shop/pos/"+path,typeof(T),Selected:selected,Roles:cashier,Fields:fields,Views:views);
        return [
            new("pos","门店 POS","订单与收银",[new("session","收银台与班次","api/shop/pos/terminals",Detail:"api/shop/pos/terminals/{id}/shift"),new("products","查商品或条码","api/shop/pos/products",["query","terminalId"]),new("checkouts","客户清单","api/shop/pos/customer-checkouts/active",["shiftId"],"checkoutKey","api/shop/pos/customer-checkouts/{id}",RequiredFilters:["shiftId"]),new("receipt","销售小票","api/shop/pos/sales/{orderId}/receipt",["orderId"],"orderId","api/shop/pos/sales/{id}/receipt")],[
                A<PosSaleInput>("sale","收款并登记销售","sales",true,fields:["lines","tender","memberCode","couponCode","redeemPoints","customerPhone"]) with{BodySource="api/shop/pos/terminals/{id}/shift",BodySourceField="shift",Views=["session"],ReplaySafe=true},
                A<PosPlatformMemberLookup>("identify","识别平台会员","platform-customer/identify"),
                A<PosMemberInput>("member","客户自愿登记本店会员","members"),
                A<PosCustomerCheckoutInput>("send","向客户发送购物清单","customer-checkouts",true,fields:["memberCode","lines","couponCode","redeemPoints"]) with{BodySource="api/shop/pos/terminals/{id}/shift",BodySourceField="shift",Views=["session"],ReplaySafe=true},
                A<PosCheckoutReceiptReview>("review-payment","核实客户付款申报","customer-checkouts/{id}/receipt-review",true,views:["checkouts"]),
                A<PosCheckoutCompletion>("complete","完成客户清单收银","customer-checkouts/{id}/complete",true,views:["checkouts"]),
                new("cancel","取消客户清单","api/shop/pos/customer-checkouts/{id}/cancel",Selected:true,Roles:cashier,Views:["checkouts"]),
                A<PosRefundInput>("refund","登记 POS 退货退款","sales/{id}/returns",true,views:["receipt"]),
                A<PosPickupInput>("pickup-preview","核对到店取货","pickup/preview"),A<PosPickupInput>("pickup","确认到店取货","pickup/redeem")
            ],cashier),
            new("payment-qrs","商户收款码","店铺管理",[new("qrs","收款码配置","api/shop/pos/payment-qrs")],[new("create","新增商户收款码","api/shop/pos/payment-qrs",typeof(PosQrWrite),Roles:["Owner"]),new("edit","修改商户收款码","api/shop/pos/payment-qrs/{id}",typeof(PosQrWrite),"PUT",true,["Owner"])],["Owner"]),
            new("pos-coupons","收银领券活动","促销活动",[new("coupon","查询券码","api/shop/pos/coupons/{code}",["code"])],[A<PosCouponCampaign>("campaign","创建领券活动","coupons/campaigns") with{Roles=["Owner"]},A<PosCouponInput>("issue","登记收银优惠券","coupons") with{Permission="pos.price_override"}],cashier)
        ];
    }
}
