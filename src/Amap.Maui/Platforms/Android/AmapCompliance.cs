#nullable enable

using Android.Content;
using Com.Amap.Api.Maps;

namespace EShop.Maui.Amap;

/// <summary>
/// 高德 SDK 的隐私合规闸门。
///
/// 高德从 Android SDK 8.1.0 起强制要求：在调用 SDK <b>任何</b>接口之前，必须先调用
/// <c>MapsInitializer.UpdatePrivacyShow(context, true, true)</c> 与
/// <c>MapsInitializer.UpdatePrivacyAgree(context, true)</c>，否则可能直接崩溃或底图空白。
/// 依据为高德开放平台《SDK合规使用方案》。
///
/// 但这两个接口的语义是「你向高德声明：已经向用户展示了隐私政策，且用户已同意」。
/// 因此不能无脑写死 true —— 那等于替用户做了并未发生的授权，属于合规违规。
/// 正确做法是：App 启动时先弹隐私政策对话框，用户点同意后再置位本类的两个开关，
/// 然后才允许创建地图。
/// </summary>
public static class AmapCompliance
{
    /// <summary>是否已向用户展示隐私政策（含高德 SDK 提供方名称、SDK 名称、收集的信息类型与政策链接）。</summary>
    public static bool HasShownPrivacyPolicy { get; set; }

    /// <summary>用户是否已明确同意该隐私政策。</summary>
    public static bool HasUserAgreed { get; set; }

    /// <summary>是否已完成 SDK 侧的合规声明，未置位前创建 MapView 属于无效调用。</summary>
    public static bool IsDeclared { get; private set; }

    /// <summary>
    /// 在获得用户同意后调用一次。重复调用是安全的。
    /// </summary>
    /// <returns>声明是否成功。返回 false 表示上层还没拿到用户同意，此时不应继续创建地图。</returns>
    public static bool TryDeclare(Context context)
    {
        if (IsDeclared)
        {
            return true;
        }

        if (!HasShownPrivacyPolicy || !HasUserAgreed)
        {
            return false;
        }

        try
        {
            // 两个 bool 参数含义为「已展示隐私政策」「已展示权限申请说明」，均须为 true。
            MapsInitializer.UpdatePrivacyShow(context, true, true);
            MapsInitializer.UpdatePrivacyAgree(context, true);

            IsDeclared = true;
            return true;
        }
        catch (Java.Lang.Throwable)
        {
            // 绑定层版本不匹配时 UpdatePrivacyShow 可能不存在或签名不同，
            // 此处吞掉以免启动即崩，由调用方通过返回值判断是否降级。
            return false;
        }
    }
}
