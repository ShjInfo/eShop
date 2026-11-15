#nullable enable
namespace eShop.ClientApp.Behaviors;

/// <summary>
///     交互反馈的总开关：由样式打开，任意面板即可获得统一的悬浮与点击反馈。
/// </summary>
/// <remarks>
///     <para>
///         典型用法是让它成为样式的一部分（见 InteractionStyles.xaml）：
///         <c>&lt;Setter Property="behaviors:InteractionFeedback.IsEnabled" Value="True" /&gt;</c>，
///         页面只引用 InteractiveRowStyle / InteractiveCardStyle，不必逐个手写 Behaviors 节点。
///     </para>
///     <para>
///         之所以用附加属性而不是直接写 Behavior：MAUI 的 Style 只能给 BindableProperty 赋值，
///         而 Behaviors 是普通集合，附加属性正好补上「样式 → 行为」这一段。
///     </para>
/// </remarks>
public static class InteractionFeedback
{
    public static readonly BindableProperty IsEnabledProperty = BindableProperty.CreateAttached(
        "IsEnabled",
        typeof(bool),
        typeof(InteractionFeedback),
        false,
        propertyChanged: OnIsEnabledChanged);

    public static bool GetIsEnabled(BindableObject bindable) => (bool)bindable.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(BindableObject bindable, bool value) =>
        bindable.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is not View view)
        {
            return;
        }

        var existing = view.Behaviors.OfType<InteractionFeedbackBehavior>().FirstOrDefault();

        if (newValue is true && existing is null)
        {
            view.Behaviors.Add(new InteractionFeedbackBehavior());
        }
        else if (newValue is not true && existing is not null)
        {
            view.Behaviors.Remove(existing);
        }
    }
}
