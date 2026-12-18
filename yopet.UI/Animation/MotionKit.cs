using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc.Motion;

namespace yopet.UI.Animation;

/// <summary>
/// 应用统一的动效工具：动效全部交给 TKCode.Arc 的弹簧引擎（MotionValue / MotionSpec / Arc 过渡），
/// 不再手写定时器逐帧插值。动效等级由 ArcTheme.MotionLevel / ArcMotion 统一控制，
/// 关闭（Off）或减弱（Reduced）时引擎自己跳变或只保留必要的过渡。
/// </summary>
public static class MotionKit
{
    // ── 动效规格 ──

    /// <summary>弹簧到目标值（默认 Snappy，可带延迟）。</summary>
    public static MotionSpec Spring(ArcSpring spring = ArcSpring.Snappy, TimeSpan? delay = null) =>
        MotionSpec.Spring(spring, delay ?? TimeSpan.Zero);

    /// <summary>标准补间（ArcEasings.Standard + 指定时长）。</summary>
    public static MotionSpec Tween(TimeSpan duration, TimeSpan? delay = null) =>
        MotionSpec.Tween(duration, ArcEasings.Standard, delay ?? TimeSpan.Zero);

    /// <summary>退场补间（ArcEasings.Exit + 指定时长）。</summary>
    public static MotionSpec Exit(TimeSpan duration, TimeSpan? delay = null) =>
        MotionSpec.Tween(duration, ArcEasings.Exit, delay ?? TimeSpan.Zero);

    /// <summary>入场补间（ArcEasings.Enter + 指定时长）。</summary>
    public static MotionSpec Enter(TimeSpan duration, TimeSpan? delay = null) =>
        MotionSpec.Tween(duration, ArcEasings.Enter, delay ?? TimeSpan.Zero);

    /// <summary>缓入缓出补间（ArcEasings.InOut + 指定时长）。</summary>
    public static MotionSpec InOut(TimeSpan duration, TimeSpan? delay = null) =>
        MotionSpec.Tween(duration, ArcEasings.InOut, delay ?? TimeSpan.Zero);

    /// <summary>物理弹簧：按「视觉时长(秒) + 回弹量(0~1)」定义，等价于 Arc 的 physical(visualDuration, bounce)。</summary>
    public static MotionSpec SpringFromVisual(double visualDurationSeconds, double bounce, TimeSpan? delay = null) =>
        MotionSpec.Spring(SpringSpec.FromVisual(visualDurationSeconds, bounce), delay ?? TimeSpan.Zero);

    /// <summary>Arc 的 CSS spring 补间（580ms linear() 弹簧曲线），用于悬停抬升、按压回弹。</summary>
    public static MotionSpec CssSpring(TimeSpan? delay = null) =>
        MotionSpec.Tween(ArcMotionPresets.CssSpring, ArcEasings.CssSpring, delay ?? TimeSpan.Zero);

    // ── Arc 过渡（替代手写 DoubleTransition / 写死时长） ──

    /// <summary>透明度过渡，Arc 预置补间。</summary>
    public static ArcDoubleTransition OpacityTransition(ArcTween tween = ArcTween.Fast) => new()
    {
        Property = Visual.OpacityProperty,
        Tween = tween,
    };

    /// <summary>任意 double 依赖属性的过渡。</summary>
    public static ArcDoubleTransition DoubleTransition(AvaloniaProperty property, ArcTween tween = ArcTween.Fast) => new()
    {
        Property = property,
        Tween = tween,
    };

    /// <summary>颜色过渡（ArcColorTransition）。</summary>
    public static ArcColorTransition ColorTransition(AvaloniaProperty property, ArcTween tween = ArcTween.Fast) => new()
    {
        Property = property,
        Tween = tween,
    };

    /// <summary>画刷过渡（ArcBrushTransition：预乘 alpha 混色，暗色下从透明过渡不会闪灰白）。</summary>
    public static ArcBrushTransition BrushTransition(AvaloniaProperty property, ArcTween tween = ArcTween.Fast) => new()
    {
        Property = property,
        Tween = tween,
    };

    /// <summary>变换集合过渡（ArcTransformOperationsTransition），配合 TranslateTransform/ScaleTransform 的渲染变换使用。</summary>
    public static ArcTransformOperationsTransition TransformTransition(AvaloniaProperty property, ArcTween tween = ArcTween.Fast) => new()
    {
        Property = property,
        Tween = tween,
    };

    /// <summary>Thickness 过渡（内边距/外边距/边框）。</summary>
    public static ArcThicknessTransition ThicknessTransition(AvaloniaProperty property, ArcTween tween = ArcTween.Fast) => new()
    {
        Property = property,
        Tween = tween,
    };

    /// <summary>阴影过渡（BoxShadows）。</summary>
    public static ArcBoxShadowsTransition BoxShadowTransition(AvaloniaProperty property, ArcTween tween = ArcTween.Fast) => new()
    {
        Property = property,
        Tween = tween,
    };

    /// <summary>特效过渡（模糊/阴影等 Effect）。</summary>
    public static ArcEffectTransition EffectTransition(AvaloniaProperty property, ArcTween tween = ArcTween.Fast) => new()
    {
        Property = property,
        Tween = tween,
    };

    /// <summary>弹簧 double 过渡（Avalonia 原生过渡管线 + Arc 弹簧物理参数）。</summary>
    public static SpringDoubleTransition SpringDoubleTransition(AvaloniaProperty property, ArcSpring spring = ArcSpring.Snappy) => new()
    {
        Property = property,
        Spring = spring,
    };

    /// <summary>弹簧变换过渡（TransformOperationsTransition + Arc 弹簧物理参数）。</summary>
    public static SpringTransformOperationsTransition SpringTransformTransition(AvaloniaProperty property, ArcSpring spring = ArcSpring.Snappy) => new()
    {
        Property = property,
        Spring = spring,
    };

    // ── 可打断数值（弹簧驱动） ──

    /// <summary>
    /// 建一个受动效等级约束的可打断数值：Changed 里把新值写回界面，之后再 <c>AnimateTo</c> 换目标即可，
    /// 中途换目标会保留当前位置与速度，不会跳变。
    /// </summary>
    public static MotionValue<double> Track(Visual owner, double initial, Action<double> onChanged)
    {
        var value = new MotionValue<double>(owner, initial, MotionVectors.Double);
        value.Changed += onChanged;
        return value;
    }

    /// <summary>
    /// 从 from 动到 to 的一次性数值动画（返回 MotionValue，中途可再 AnimateTo 换目标）。
    /// 只是 Track + AnimateTo 的便捷组合。
    /// </summary>
    public static MotionValue<double> Animate(
        Visual owner, double from, double to, MotionSpec spec, Action<double> onChanged)
    {
        var value = Track(owner, from, onChanged);
        _ = value.AnimateTo(to, spec);
        return value;
    }

    /// <summary>把控件淡到目标透明度，返回 MotionValue（可再 AnimateTo 改目标）。</summary>
    public static MotionValue<double> Fade(
        Control target, double toOpacity, MotionSpec? spec = null, Action? onCompleted = null)
    {
        var value = Track(target, target.Opacity, opacity => target.Opacity = opacity);
        _ = FadeAsync(value, toOpacity, spec ?? Spring(), onCompleted);
        return value;
    }

    private static async Task FadeAsync(
        MotionValue<double> value, double toOpacity, MotionSpec spec, Action? onCompleted)
    {
        bool completed;
        try
        {
            completed = await value.AnimateTo(toOpacity, spec);
        }
        catch
        {
            return;
        }
        if (completed) onCompleted?.Invoke();
    }

    // ── 退场 ──

    /// <summary>
    /// 退场动画：位移 + 淡出，和 Reveal 配对。结束后可选隐藏控件。
    /// </summary>
    public static void PlayExit(
        Control control,
        double offsetY = -8,
        double toOpacity = 0,
        ArcSpring spring = ArcSpring.Snappy,
        Action? onCompleted = null,
        bool hideOnCompleted = false)
    {
        var translate = control.RenderTransform as TranslateTransform;
        if (translate is null)
        {
            translate = new TranslateTransform();
            control.RenderTransform = translate;
        }

        var startOpacity = control.Opacity;
        var startY = translate.Y;
        var progress = new MotionValue<double>(control, 0, MotionVectors.Double);
        progress.Changed += t =>
        {
            control.Opacity = startOpacity + (toOpacity - startOpacity) * t;
            translate.Y = startY + (offsetY - startY) * t;
        };
        _ = RunExitAsync(progress, spring, onCompleted, hideOnCompleted, control);
    }

    private static async Task RunExitAsync(
        MotionValue<double> value, ArcSpring spring, Action? onCompleted, bool hide, Control control)
    {
        bool completed;
        try
        {
            completed = await value.AnimateTo(1, MotionSpec.Spring(spring, TimeSpan.Zero));
        }
        catch
        {
            value.Dispose();
            return;
        }
        value.Dispose();
        if (!completed) return;
        if (hide) control.IsVisible = false;
        onCompleted?.Invoke();
    }

    // ── 循环帧 / 时间轴 ──

    /// <summary>
    /// Arc LiveLoop 便捷入口：每帧回调收到秒级 dt，返回 false 结束循环。
    /// 仅在 owner 可见/在视口内（tracksViewport）且达到动效等级时请求帧，暂停后恢复相位连续。
    /// </summary>
    public static LiveLoop RunLoop(
        Visual owner,
        Func<double, bool> onFrame,
        ArcMotionLevel minimumLevel = ArcMotionLevel.Full,
        bool tracksViewport = false)
    {
        var loop = new LiveLoop(owner, onFrame)
        {
            MinimumLevel = minimumLevel,
            TracksViewport = tracksViewport,
        };
        loop.Start();
        return loop;
    }

    /// <summary>
    /// Arc MotionTimeline：线性 0→1 的时钟（进度条、旋转、倒计时），可循环。
    /// 属于「功能上报」而非装饰，因此在 Reduced 动效等级下仍照常运行。
    /// </summary>
    public static MotionTimeline StartClock(
        Visual owner, TimeSpan revolution, Action<double> onPhase, bool loop = true)
    {
        var timeline = new MotionTimeline(owner);
        timeline.Changed += onPhase;
        if (loop)
            timeline.Completed += () => timeline.Start(revolution, 0);
        timeline.Start(revolution, 0);
        return timeline;
    }

    /// <summary>
    /// 抖动提示：由 Arc MotionTimeline 驱动的衰减正弦位移（如校验失败、拒绝操作时）。
    /// </summary>
    public static MotionTimeline Shake(
        Control control, double amplitude = 6, int cycles = 3, TimeSpan? duration = null)
    {
        var translate = control.RenderTransform as TranslateTransform;
        if (translate is null)
        {
            translate = new TranslateTransform();
            control.RenderTransform = translate;
        }

        var length = duration ?? TimeSpan.FromMilliseconds(360);
        var timeline = new MotionTimeline(control);
        timeline.Changed += t =>
            translate.X = Math.Sin(t * cycles * 2 * Math.PI) * amplitude * (1 - t);
        timeline.Completed += () => translate.X = 0;
        timeline.Start(length, 0);
        return timeline;
    }

    // ── 入场 / 错峰 ──

    public static IDisposable FollowHeight(Control source, Control target, double extra = 0) =>
        new HeightFollower(source, target, extra);

    public static void PrepareReveal(Control control, double offsetY = 8, double fromOpacity = 0)
    {
        control.Opacity = fromOpacity;
        control.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        if (control.RenderTransform is TranslateTransform translate)
            translate.Y = offsetY;
        else
            control.RenderTransform = new TranslateTransform(0, offsetY);
    }

    public static void PlayReveal(
        Control control,
        double offsetY = 8,
        double fromOpacity = 0,
        ArcSpring spring = ArcSpring.Snappy,
        TimeSpan? delay = null)
    {
        var translate = control.RenderTransform as TranslateTransform;
        if (translate is null)
        {
            translate = new TranslateTransform(0, offsetY);
            control.RenderTransform = translate;
        }

        control.Opacity = fromOpacity;
        var progress = new MotionValue<double>(control, 0, MotionVectors.Double);
        progress.Changed += value =>
        {
            control.Opacity = fromOpacity + (1 - fromOpacity) * value;
            translate.Y = offsetY * (1 - value);
        };

        _ = RunRevealAsync(progress, MotionSpec.Spring(spring, delay ?? TimeSpan.Zero));
    }

    private static async Task RunRevealAsync(MotionValue<double> value, MotionSpec spec)
    {
        try
        {
            await value.AnimateTo(1, spec);
        }
        catch
        {
            // 动画被控件销毁打断时忽略
        }
        finally
        {
            value.Dispose();
        }
    }

    public static void Reveal(
        Control control,
        double offsetY = 8,
        double fromOpacity = 0,
        ArcSpring spring = ArcSpring.Snappy)
    {
        PrepareReveal(control, offsetY, fromOpacity);
        PlayReveal(control, offsetY, fromOpacity, spring);
    }

    public static void PrepareStagger(
        IEnumerable<Control> controls,
        double offsetY = 8,
        double fromOpacity = 0)
    {
        foreach (var control in controls)
            PrepareReveal(control, offsetY, fromOpacity);
    }

    public static void PlayStagger(
        IEnumerable<Control> controls,
        double offsetY = 8,
        double fromOpacity = 0,
        int staggerMs = 20,
        ArcSpring spring = ArcSpring.Snappy)
    {
        var list = controls as IReadOnlyList<Control> ?? controls.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var delay = TimeSpan.FromMilliseconds(Math.Min(i, 12) * staggerMs);
            PlayReveal(list[i], offsetY, fromOpacity, spring, delay);
        }
    }

    public static void StaggerReveal(
        IEnumerable<Control> controls,
        double offsetY = 8,
        double fromOpacity = 0,
        int staggerMs = 20,
        ArcSpring spring = ArcSpring.Snappy)
    {
        PrepareStagger(controls, offsetY, fromOpacity);
        PlayStagger(controls, offsetY, fromOpacity, staggerMs, spring);
    }

    private sealed class HeightFollower : IDisposable
    {
        private readonly Control _source;
        private readonly Control _target;
        private readonly double _extra;
        private bool _disposed;

        public HeightFollower(Control source, Control target, double extra)
        {
            _source = source;
            _target = target;
            _extra = extra;
            _source.LayoutUpdated += OnLayoutUpdated;
            _source.PropertyChanged += OnPropertyChanged;
            Update();
        }

        private void OnLayoutUpdated(object? sender, EventArgs e) => Update();

        private void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Layoutable.HeightProperty || e.Property == Layoutable.BoundsProperty)
                Update();
        }

        private void Update()
        {
            if (_disposed) return;

            var height = _source.Height;
            if (!double.IsFinite(height) || height <= 0)
                height = _source.Bounds.Height;
            if (!double.IsFinite(height) || height <= 0)
                return;

            var wanted = Math.Max(0, height + _extra);
            if (Math.Abs(_target.Height - wanted) > 0.1)
                _target.Height = wanted;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _source.LayoutUpdated -= OnLayoutUpdated;
            _source.PropertyChanged -= OnPropertyChanged;
        }
    }
}
