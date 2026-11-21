using eShop.Shop.API;

namespace eShop.ClientApp.Services.Shops;

internal sealed record ShopOpeningMenuAccess(bool Restricted,bool CanRead,string Message);

internal static class ShopOpeningAccess
{
    internal static bool IsBusinessMenu(string key)=>key is "shop-pos" or "shop-finance-inventory" or "shop-orders"
        or "shop-returns" or "shop-purchases" or "shop-payables" or "shop-inventory-reports";

    internal static ShopOpeningMenuAccess Menu(string key,ShopCapabilitiesDto state)
    {
        var history=IsBusinessMenu(key)&&key!="shop-pos";
        if(IsBusinessMenu(key))
        {
            if(state is null)return new(true,history,"暂时无法确认本店库存启用状态，请刷新后重试。历史记录仍可只读查看。");
            if(!state.InventoryEnabled)return new(true,history,"请先完成开店设置并启用库存。基础资料和历史记录可以查看，库存业务暂不能办理。");
            if(state.WriteMode!=0)return new(true,history,"本店正在核对期初或处于维护模式，相关业务暂不能修改，历史记录仍可查看。");
        }
        if(key=="shop-products"&&state is {WriteMode:not 0})
            return new(true,true,"本店正在核对期初或处于维护模式，商品资料可查看，影响期初的修改已暂停。");
        return new(false,true,"");
    }
}
