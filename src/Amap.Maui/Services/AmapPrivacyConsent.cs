#nullable enable

namespace EShop.Maui.Amap;

/// <summary>
/// 高德地图隐私同意流程。
///
/// 为什么必须先同意再建地图：高德 Android SDK 8.1.0+ 要求在调用 SDK 任何接口前先做
/// 隐私合规声明（见 <see cref="AmapCompliance"/>），而 MAUI 的 Handler 在创建
/// 平台视图时就会调用 SDK。因此同意流程必须发生在 NativeMap 被加入可视树之前，
/// 不能等页面渲染完再补弹窗——那样 SDK 早已被触碰，声明就失去意义。
///
/// 合规要求（高德开放平台《SDK合规使用方案》）：App 隐私政策中须列出 SDK 提供方
/// 公司名称、SDK 名称、使用目的、收集的个人信息类型与第三方隐私政策链接，
/// 并以合适方式告知用户、取得同意。本类的披露文案即为此准备。
///
/// 刻意不改动 ISettingsService：同意状态属于地图模块的局部状态，直接用 Preferences
/// 持久化即可，避免为一个开关去改动跨全平台共享的服务契约。
/// </summary>
public static class MapPrivacyConsent
{
    /// <summary>Preferences 中记录用户是否已同意的键。</summary>
    private const string ConsentKey = "amap_privacy_consent_accepted";

    public const string ProviderName = "北京高德图强科技有限公司";

    public const string SdkNames = "高德地图开放平台 Android SDK（3D地图SDK、定位SDK、搜索SDK）";

    public const string Purpose = "为了实现地图展示、定位与搜索服务";

    /// <summary>
    /// 需披露的个人信息类型。措辞对齐高德官方要求，不要自行删减，
    /// 少列一项即构成披露不完整。
    /// </summary>
    public const string CollectedInfo =
        "经纬度、搜索词、设备信息（如 IP 地址、GNSS 信息、网络类型、WiFi 状态、WiFi 参数、" +
        "WiFi 列表、WiFi 信号强度、WiFi 网关地址、SSID、BSSID、基站信息、传感器信息" +
        "（矢量、加速度、压力、方向、地磁）、设备信号强度信息）、OAID、当前应用信息" +
        "（应用名、应用版本号）、设备参数及系统信息（设备品牌及型号、操作系统、运营商信息、屏幕分辨率）";

    public const string PolicyUrl = "https://lbs.amap.com/pages/privacy/";

    /// <summary>用户是否已在此设备上同意过。同意后不再重复打扰。</summary>
    public static bool HasConsented => Preferences.Get(ConsentKey, false);

    /// <summary>
    /// 记录用户的选择。拒绝时写入 false 而非删除键，便于区分「从未询问」与「已拒绝」。
    /// </summary>
    public static void RecordDecision(bool accepted) => Preferences.Set(ConsentKey, accepted);

    /// <summary>撤销同意（例如在设置页提供「撤回地图隐私授权」入口时调用）。</summary>
    public static void RevokeConsent()
    {
        Preferences.Remove(ConsentKey);
        AmapCompliance.HasUserAgreed = false;
    }

    /// <summary>
    /// 用户同意后调用：置位合规开关并向高德 SDK 声明。
    /// 必须在创建任何地图控件之前调用成功，否则地图会白屏或崩溃。
    /// </summary>
    public static bool TryDeclareCompliance()
    {
        // 两个开关的语义是「已向用户展示隐私政策」与「用户已同意」。
        // 只有在真实走完同意流程后才置位，绝不能硬编码为 true。
        AmapCompliance.HasShownPrivacyPolicy = true;
        AmapCompliance.HasUserAgreed = true;

        var context = Platform.CurrentActivity ?? Android.App.Application.Context;

        return AmapCompliance.TryDeclare(context);
    }

    /// <summary>
    /// 构建隐私同意界面。刻意用代码而非 XAML 构建：
    /// 本文件受 MAP_AMAP 条件编译控制，若用 XAML 还需在 csproj 里同步维护
    /// 条件 Include，两处状态容易走偏。
    /// </summary>
    /// <param name="onAccepted">用户点「同意」后的回调。</param>
    /// <param name="onDeclined">用户点「不同意」后的回调。</param>
    public static View BuildConsentView(Func<Task> onAccepted, Func<Task> onDeclined)
    {
        var disclosure = new Label
        {
            Text =
                "在使用地图功能前，请阅读并同意以下第三方 SDK 信息共享说明：\n\n" +
                $"· SDK 提供方：{ProviderName}\n" +
                $"· SDK 名称：{SdkNames}\n" +
                $"· 使用目的：{Purpose}\n" +
                $"· 收集的个人信息类型：{CollectedInfo}\n" +
                "· 信息收集方式：SDK 本机采集",
            FontSize = 13,
            LineHeight = 1.35,
            TextColor = Color.FromArgb("#333333"),
        };

        var policyLink = new Label
        {
            Text = "查看《高德地图开放平台隐私权政策》",
            FontSize = 13,
            TextColor = Color.FromArgb("#1A73E8"),
            TextDecorations = TextDecorations.Underline,
        };

        // 用可点击文字打开政策原文，而非把长 URL 直接铺在界面上。
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            try
            {
                await Browser.Default.OpenAsync(PolicyUrl, BrowserLaunchMode.SystemPreferred).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AMAP] 打开隐私政策失败：{ex}");
            }
        };
        policyLink.GestureRecognizers.Add(tap);

        var acceptButton = new Button
        {
            Text = "同意并继续",
            BackgroundColor = Color.FromArgb("#1A73E8"),
            TextColor = Colors.White,
            CornerRadius = 6,
            HeightRequest = 44,
        };

        var declineButton = new Button
        {
            Text = "不同意",
            BackgroundColor = Colors.Transparent,
            TextColor = Color.FromArgb("#666666"),
            BorderColor = Color.FromArgb("#CCCCCC"),
            BorderWidth = 1,
            CornerRadius = 6,
            HeightRequest = 44,
        };

        acceptButton.Clicked += async (_, _) =>
        {
            acceptButton.IsEnabled = false;
            declineButton.IsEnabled = false;
            await onAccepted().ConfigureAwait(true);
        };

        declineButton.Clicked += async (_, _) =>
        {
            acceptButton.IsEnabled = false;
            declineButton.IsEnabled = false;
            await onDeclined().ConfigureAwait(true);
        };

        var titleLabel = new Label
        {
            Text = "地图服务隐私说明",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 8, 0, 16),
        };

        var scroll = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children = { disclosure, policyLink },
            },
        };

        // 用静态 Grid.SetRow 而非 .Row() 扩展方法：后者在本项目引用的
        // Microsoft.Maui.Controls 9.0.30 下不可用（编译报 CS1061）。
        Grid.SetRow(titleLabel, 0);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(acceptButton, 2);
        Grid.SetRow(declineButton, 3);

        return new Grid
        {
            Padding = new Thickness(24),
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
            },
            Children = { titleLabel, scroll, acceptButton, declineButton },
        };
    }

    /// <summary>
    /// 用户拒绝后展示的界面，并提供再次查看与同意的入口——
    /// 拒绝不应把功能永久锁死，用户随时可以改变主意。
    /// </summary>
    public static View BuildDeclinedView(Func<Task> onRetry)
    {
        var retryButton = new Button
        {
            Text = "重新查看并同意",
            BackgroundColor = Color.FromArgb("#1A73E8"),
            TextColor = Colors.White,
            CornerRadius = 6,
            HeightRequest = 44,
        };

        retryButton.Clicked += async (_, _) => await onRetry().ConfigureAwait(true);

        return new VerticalStackLayout
        {
            Padding = new Thickness(24),
            Spacing = 16,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label
                {
                    Text = "地图功能不可用",
                    FontSize = 17,
                    FontAttributes = FontAttributes.Bold,
                    HorizontalOptions = LayoutOptions.Center,
                },
                new Label
                {
                    Text = "你未同意高德地图 SDK 的隐私政策，地图无法加载。" +
                           "同意后即可查看门店位置并使用导航。",
                    FontSize = 13,
                    LineHeight = 1.35,
                    HorizontalTextAlignment = TextAlignment.Center,
                    TextColor = Color.FromArgb("#666666"),
                },
                retryButton,
            },
        };
    }
}
