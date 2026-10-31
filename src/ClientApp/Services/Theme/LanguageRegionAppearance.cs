using System.Globalization;

namespace eShop.ClientApp.Services.Theme;

public static class LanguageRegionAppearance
{
    public const string SystemCode = "System";
    public const string DefaultCode = SystemCode;

    private static readonly string DeviceCultureCode = GetDeviceCultureCode();

    private static readonly HashSet<string> SupportedCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "zh-CN",
        "zh-TW",
        "en-US",
        "ja-JP"
    };

    public static string Normalize(string code) =>
        string.Equals(code, SystemCode, StringComparison.OrdinalIgnoreCase) ||
        SupportedCodes.Contains(code ?? string.Empty)
            ? code
            : DefaultCode;

    public static void Apply(string code)
    {
        var normalizedCode = Normalize(code);
        var cultureCode = string.Equals(normalizedCode, SystemCode, StringComparison.OrdinalIgnoreCase)
            ? DeviceCultureCode
            : normalizedCode;
        var culture = CultureInfo.GetCultureInfo(cultureCode);

        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        ApplyApplicationResources(culture);
    }

    public static void RefreshApplicationResources() =>
        ApplyApplicationResources(CultureInfo.CurrentUICulture);

    private static string GetDeviceCultureCode()
    {
        var cultureName = CultureInfo.CurrentUICulture.Name;
        return string.IsNullOrWhiteSpace(cultureName) ? "zh-CN" : cultureName;
    }

    private static void ApplyApplicationResources(CultureInfo culture)
    {
        var resources = Application.Current?.Resources;
        if (resources is null)
        {
            return;
        }

        foreach (var (key, value) in GetStrings(culture))
        {
            resources[key] = value;
        }
    }

    private static IReadOnlyDictionary<string, string> GetStrings(CultureInfo culture)
    {
        if (culture.Name.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ||
            culture.Name.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
            culture.Name.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            culture.Name.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase))
        {
            return TraditionalChineseStrings;
        }

        if (culture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase))
        {
            return SimplifiedChineseStrings;
        }

        if (culture.TwoLetterISOLanguageName.Equals("ja", StringComparison.OrdinalIgnoreCase))
        {
            return JapaneseStrings;
        }

        return EnglishStrings;
    }

    private static readonly IReadOnlyDictionary<string, string> SimplifiedChineseStrings =
        new Dictionary<string, string>
        {
            ["TabMap"] = "地图",
            ["TabLogin"] = "登录",
            ["TabProfile"] = "我的",
            ["ProfileTitle"] = "我的",
            ["SettingsTitle"] = "设置",
            ["SettingsAction"] = "设置",
            ["MyOrdersTitle"] = "我的订单",
            ["MyOrdersDescription"] = "查看订单与配送状态",
            ["NoOrders"] = "暂无订单",
            ["ShopManagementTitle"] = "店铺管理",
            ["ShopManagementDescription"] = "管理店铺资料与商品",
            ["ProductManagementTitle"] = "商品管理",
            ["ProductManagementDescription"] = "添加、修改、删除商品及上传商品图片",
            ["LanguageRegionTitle"] = "语言和地区",
            ["LanguageRegionDescription"] = "用于界面语言以及日期和数字格式",
            ["CatalogBackgroundTitle"] = "Catalog 背景颜色",
            ["CatalogBackgroundDescription"] = "默认跟随 Shell.BackgroundColor",
            ["BackgroundColorTitle"] = "背景颜色",
            ["CurrencyTitle"] = "货币",
            ["CurrencyDescription"] = "用于商品价格与结算金额"
        };

    private static readonly IReadOnlyDictionary<string, string> TraditionalChineseStrings =
        new Dictionary<string, string>
        {
            ["TabMap"] = "地圖",
            ["TabLogin"] = "登入",
            ["TabProfile"] = "我的",
            ["ProfileTitle"] = "我的",
            ["SettingsTitle"] = "設定",
            ["SettingsAction"] = "設定",
            ["MyOrdersTitle"] = "我的訂單",
            ["MyOrdersDescription"] = "查看訂單與配送狀態",
            ["NoOrders"] = "暫無訂單",
            ["ShopManagementTitle"] = "店鋪管理",
            ["ShopManagementDescription"] = "管理店鋪資料與商品",
            ["ProductManagementTitle"] = "商品管理",
            ["ProductManagementDescription"] = "新增、修改、刪除商品及上傳商品圖片",
            ["LanguageRegionTitle"] = "語言和地區",
            ["LanguageRegionDescription"] = "用於介面語言以及日期和數字格式",
            ["CatalogBackgroundTitle"] = "Catalog 背景顏色",
            ["CatalogBackgroundDescription"] = "預設跟隨 Shell.BackgroundColor",
            ["BackgroundColorTitle"] = "背景顏色",
            ["CurrencyTitle"] = "貨幣",
            ["CurrencyDescription"] = "用於商品價格與結算金額"
        };

    private static readonly IReadOnlyDictionary<string, string> EnglishStrings =
        new Dictionary<string, string>
        {
            ["TabMap"] = "MAP",
            ["TabLogin"] = "LOGIN",
            ["TabProfile"] = "MY ACCOUNT",
            ["ProfileTitle"] = "My Account",
            ["SettingsTitle"] = "Settings",
            ["SettingsAction"] = "Settings",
            ["MyOrdersTitle"] = "My Orders",
            ["MyOrdersDescription"] = "View orders and delivery status",
            ["NoOrders"] = "No orders",
            ["ShopManagementTitle"] = "Shop Management",
            ["ShopManagementDescription"] = "Manage shop details and products",
            ["ProductManagementTitle"] = "Product Management",
            ["ProductManagementDescription"] = "Add, edit, delete products and upload images",
            ["LanguageRegionTitle"] = "Language and Region",
            ["LanguageRegionDescription"] = "Controls the UI language, date, and number formats",
            ["CatalogBackgroundTitle"] = "Catalog background",
            ["CatalogBackgroundDescription"] = "Uses Shell.BackgroundColor by default",
            ["BackgroundColorTitle"] = "Background color",
            ["CurrencyTitle"] = "Currency",
            ["CurrencyDescription"] = "Used for product prices and checkout totals"
        };

    private static readonly IReadOnlyDictionary<string, string> JapaneseStrings =
        new Dictionary<string, string>
        {
            ["TabMap"] = "地図",
            ["TabLogin"] = "ログイン",
            ["TabProfile"] = "マイページ",
            ["ProfileTitle"] = "マイページ",
            ["SettingsTitle"] = "設定",
            ["SettingsAction"] = "設定",
            ["MyOrdersTitle"] = "注文履歴",
            ["MyOrdersDescription"] = "注文と配送状況を確認",
            ["NoOrders"] = "注文はありません",
            ["ShopManagementTitle"] = "店舗管理",
            ["ShopManagementDescription"] = "店舗情報と商品を管理",
            ["ProductManagementTitle"] = "商品管理",
            ["ProductManagementDescription"] = "商品の追加、編集、削除、画像アップロード",
            ["LanguageRegionTitle"] = "言語と地域",
            ["LanguageRegionDescription"] = "表示言語、日付、数値形式に使用します",
            ["CatalogBackgroundTitle"] = "Catalog の背景色",
            ["CatalogBackgroundDescription"] = "既定では Shell.BackgroundColor に従います",
            ["BackgroundColorTitle"] = "背景色",
            ["CurrencyTitle"] = "通貨",
            ["CurrencyDescription"] = "商品価格と決済金額に使用します"
        };
}
