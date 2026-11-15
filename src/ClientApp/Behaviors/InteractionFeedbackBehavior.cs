#nullable enable
using CommunityToolkit.Maui.Views;
using Microsoft.Maui.Devices;

namespace eShop.ClientApp.Behaviors;

/// <summary>
///     面板级交互反馈：悬浮时轻微放大并切换到悬浮状态，点击时先收缩再回弹。
/// </summary>
/// <remarks>
///     <para>
///         由 <see cref="InteractionFeedback.IsEnabledProperty" /> 附加属性自动挂载，视觉状态
///         （Normal / Hover / Pressed）定义在 InteractionStyles.xaml 的样式里，
///         这里只负责切换状态与播放缩放动画 —— 因此同一套反馈可复用到任意面板。
///     </para>
///     <para>
///         点击信号按平台取最稳妥的来源：桌面端用指针按下 / 抬起，反馈即时且不影响面板原有的点击命令；
///         触屏端没有悬浮，折叠面板的标题行改由 <see cref="Expander.ExpandedChanged" /> 触发，
///         普通面板则补一个只播动画的点击手势（与页面已有的点击命令同属一个元素，互不抢占）。
///     </para>
/// </remarks>
public sealed class InteractionFeedbackBehavior : Behavior<View>
{
    /// <summary>常态，与样式里的初始外观一致。</summary>
    public const string NormalState = "Normal";

    /// <summary>指针悬浮态。</summary>
    public const string HoverState = "Hover";

    /// <summary>按下态，底色或描边比悬浮再深一档。</summary>
    public const string PressedState = "Pressed";

    // 动效参数集中在此：幅度小、时长短，面板不会在纵向列表里跳得过于夸张。
    private const string ScaleAnimationName = "InteractionFeedbackScale";
    private const double HoverScale = 1.02;
    private const double PressedScale = 0.97;
    private const uint HoverLength = 140;
    private const uint PressLength = 80;
    private const uint ReleaseLength = 220;

    private View? _view;
    private Expander? _expander;
    private PointerGestureRecognizer? _pointer;
    private TapGestureRecognizer? _tap;
    private bool _isPointerOver;

    protected override void OnAttachedTo(View view)
    {
        base.OnAttachedTo(view);

        _view = view;

        // 样式可能在视图已经显示之后才套上（例如运行时换样式），两种时机都要覆盖。
        if (view.IsLoaded)
        {
            AttachInput(view);
        }
        else
        {
            view.Loaded += OnViewLoaded;
        }
    }

    protected override void OnDetachingFrom(View view)
    {
        view.Loaded -= OnViewLoaded;

        if (_pointer is not null)
        {
            _pointer.PointerEntered -= OnPointerEntered;
            _pointer.PointerExited -= OnPointerExited;
            _pointer.PointerPressed -= OnPointerPressed;
            _pointer.PointerReleased -= OnPointerReleased;
            view.GestureRecognizers.Remove(_pointer);
            _pointer = null;
        }

        if (_tap is not null)
        {
            _tap.Tapped -= OnTapped;
            view.GestureRecognizers.Remove(_tap);
            _tap = null;
        }

        if (_expander is not null)
        {
            _expander.ExpandedChanged -= OnExpandedChanged;
            _expander = null;
        }

        // 回到初始外观，避免行为被移除后残留悬浮 / 按下效果。
        view.AbortAnimation(ScaleAnimationName);
        view.Scale = 1;
        VisualStateManager.GoToState(view, NormalState);

        _view = null;
        _isPointerOver = false;

        base.OnDetachingFrom(view);
    }

    private void OnViewLoaded(object? sender, EventArgs e)
    {
        if (_view is null)
        {
            return;
        }

        _view.Loaded -= OnViewLoaded;
        AttachInput(_view);
    }

    private void AttachInput(View view)
    {
        if (DeviceInfo.Idiom == DeviceIdiom.Desktop)
        {
            // 桌面端：进入、按下、抬起都有指针事件，反馈最即时。
            _pointer = new PointerGestureRecognizer();
            _pointer.PointerEntered += OnPointerEntered;
            _pointer.PointerExited += OnPointerExited;
            _pointer.PointerPressed += OnPointerPressed;
            _pointer.PointerReleased += OnPointerReleased;
            view.GestureRecognizers.Add(_pointer);
            return;
        }

        // 触屏端没有悬浮，也没有独立的按下事件，按面板类型挑点击信号。
        _expander = FindAncestor<Expander>(view);

        if (_expander is not null)
        {
            _expander.ExpandedChanged += OnExpandedChanged;
            return;
        }

        _tap = new TapGestureRecognizer();
        _tap.Tapped += OnTapped;
        view.GestureRecognizers.Add(_tap);
    }

    private static T? FindAncestor<T>(Element element)
        where T : Element
    {
        for (var parent = element.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is T match)
            {
                return match;
            }
        }

        return null;
    }

    private void OnPointerEntered(object? sender, PointerEventArgs e)
    {
        _isPointerOver = true;
        GoToState(HoverState);
        AnimateScale(_view, HoverScale, HoverLength, Easing.CubicOut);
    }

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        _isPointerOver = false;
        GoToState(NormalState);
        AnimateScale(_view, 1, HoverLength, Easing.CubicOut);
    }

    private void OnPointerPressed(object? sender, PointerEventArgs e)
    {
        GoToState(PressedState);
        AnimateScale(_view, PressedScale, PressLength, Easing.CubicOut);
    }

    private void OnPointerReleased(object? sender, PointerEventArgs e)
    {
        GoToState(_isPointerOver ? HoverState : NormalState);
        AnimateScale(_view, _isPointerOver ? HoverScale : 1, ReleaseLength, Easing.SpringOut);
    }

    private void OnExpandedChanged(object? sender, EventArgs e) => PlayBounce();

    private void OnTapped(object? sender, TappedEventArgs e) => PlayBounce();

    // 触屏没有单独的按下 / 抬起事件，用一次短促的收缩 + 回弹代替。
    private void PlayBounce()
    {
        var view = _view;
        if (view is null)
        {
            return;
        }

        GoToState(PressedState);

        new Animation(v => view.Scale = v, view.Scale, PressedScale, Easing.CubicOut)
            .Commit(view, ScaleAnimationName, 16, PressLength, finished: (_, canceled) =>
            {
                // 被下一次交互打断时不再续播，交给新的动画接管。
                if (canceled)
                {
                    return;
                }

                GoToState(NormalState);
                AnimateScale(view, 1, ReleaseLength, Easing.SpringOut);
            });
    }

    private void AnimateScale(View? view, double scale, uint length, Easing easing)
    {
        if (view is null || Math.Abs(view.Scale - scale) < 0.001)
        {
            return;
        }

        // 所有缩放共用一个动画名：后一次提交会中止前一次，避免比例停在中间值。
        new Animation(v => view.Scale = v, view.Scale, scale, easing)
            .Commit(view, ScaleAnimationName, 16, length);
    }

    private void GoToState(string state)
    {
        if (_view is not null)
        {
            VisualStateManager.GoToState(_view, state);
        }
    }
}
