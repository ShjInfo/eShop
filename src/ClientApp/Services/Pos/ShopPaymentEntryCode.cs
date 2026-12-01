using System.Globalization;

namespace eShop.ClientApp.Services.Pos;

// A public shop locator, never a payment authorization or a customer identity.
public static class ShopPaymentEntryCode
{
    private const string Prefix="JSH-SHOP-PAY:1:";
    public static string Create(int shopId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(shopId);
        return Prefix+shopId.ToString(CultureInfo.InvariantCulture);
    }
    public static bool TryRead(string value,out int shopId)
    {
        shopId=0;
        if(value is null||value.Length>64)return false;
        var code=value.Trim();
        if(!code.StartsWith(Prefix,StringComparison.Ordinal))return false;
        var digits=code.AsSpan(Prefix.Length);
        if(digits.Length==0||digits[0]=='0')return false;
        foreach(var digit in digits)if(digit is <'0' or >'9')return false;
        return int.TryParse(digits,NumberStyles.None,CultureInfo.InvariantCulture,out shopId)&&shopId>0;
    }
}
