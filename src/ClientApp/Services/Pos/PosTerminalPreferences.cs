#nullable enable
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Pos;

internal static class PosTerminalPreferences
{
    internal static string Key(bool direct,PosSaleScope scope)
    {
        if(scope is not {ShopId:>0}||scope.Cashier==Guid.Empty)
            throw new InvalidOperationException("终端偏好必须属于已核验的店铺和收银员。");
        return $"pos-terminal/{direct}/{scope.ShopId}/{scope.Cashier:N}";
    }
}
