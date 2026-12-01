using System.Globalization;

namespace eShop.ClientApp.Converters;

// Presentation only: authorization continues to use the unchanged role claims.
public sealed class ProfileRoleCaptionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text=value?.ToString()??"";
        var roles=text.Split([',',';','|'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(roles.Contains("PlatformAdministrators")||roles.Contains("Administrators"))return "平台管理员";
        if(roles.Contains(eShop.Community.CommunityCaptainRole.SystemName))return eShop.Community.CommunityCaptainRole.Name;
        if(roles.Contains("Investors"))return "投资人";
        if(roles.Contains("ShopAdministrator")||roles.Contains("ShopAdministrators"))return "商家";
        if(roles.Contains("Cashier"))return "收银员";
        if(roles.Contains("Accountant"))return "会计";
        if(roles.Contains("PlatformLedgerReaders"))return "账本读者";
        if(roles.Contains("Registered"))return "注册客户";
        if(roles.Contains("Guests"))return "游客";
        return text.Any(character=>character is >= '\u4e00' and <= '\u9fff')?text:"客户";
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
