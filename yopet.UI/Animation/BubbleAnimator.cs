using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;

namespace yopet.UI.Animation;

/// <summary>
/// 气泡统一动效与调度（文本气泡与自定义内容共用）：
///   - 轮换：旧气泡上移 + 上半部渐变透明 + 淡出，换内容后新气泡从下方顶上来淡入；
///   - 首次出现：气泡原地淡入上移；
///   - 收起：先退场再隐藏；
///   - 同屏只保留最新一份待处理请求，所有请求都回到 UI 线程串行执行。
/// 只操作真实气泡控件，不做截图，因此不会改变气泡尺寸或产生重影。
/// </summary>
internal sealed class BubbleAnimator : IDisposable
{
    private const double SlidePx = 26;
    private const int LayoutSettleMs = 16;
    private static readonly TimeSpan ExitDuration = TimeSpan.FromMilliseconds(230);
    private static readonly TimeSpan EnterDuration = TimeSpan.FromMilliseconds(300);

    private readonly Control _root;
    private readonly Popup _popup;
    private readonly Func<bool> _isCustomContentActive;
    private readonly TranslateTransform _rootTranslate = new();

    private (Action Apply, bool Hide)? _pending;
    private Task? _worker;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public BubbleAnimator(Control root, Popup popup, Func<bool> isCustomContentActive)
    {
        _root = root;
        _popup = popup;
        _isCustomContentActive = isCustomContentActive;
        _root.RenderTransform = _rootTranslate;
    }

    /// <summary>请求显示/替换文本气泡内容；返回 true 表示已接管调度。</summary>
    public bool Swap(Action apply)
    {
        Dispatcher.UIThread.Post(() => Enqueue(apply, hide: false, allowDuringCustom: false));
        return true;
    }

    /// <summary>请求收起文本气泡；返回 true 表示已接管调度。</summary>
    public bool Hide(Action hide)
    {
        Dispatcher.UIThread.Post(() => Enqueue(hide, hide: true, allowDuringCustom: false));
        return true;
    }

    /// <summary>请求显示/替换自定义气泡内容（与文本气泡共用同一套退场/入场动画）。</summary>
    public void SwapCustom(Action apply) =>
        Dispatcher.UIThread.Post(() => Enqueue(apply, hide: false, allowDuringCustom: true));

    /// <summary>请求收起自定义气泡内容（先播退场动画，再清空内容）。</summary>
    public void HideCustom(Action hide) =>
        Dispatcher.UIThread.Post(() => Enqueue(hide, hide: true, allowDuringCustom: true));

    /// <summary>Popup 关闭后清理：有动画在跑时交给状态机收尾，避免吞掉刚排队的新消息。</summary>
    public void OnPopupClosed()
    {
        if (_worker is { IsCompleted: false }) return;
        ResetVisual();
    }

    private void Enqueue(Action apply, bool hide, bool allowDuringCustom)
    {
        if (_disposed)
        {
            apply();
            return;
        }

        // 自定义内容占着气泡时，文本层更新直接生效，不要把自定义卡片一起带动画；
        // 自定义内容自身的替换/收起传 allowDuringCustom=true，走同一套动画状态机。
        if (!allowDuringCustom && _isCustomContentActive())
        {
            apply();
            return;
        }

        // 只保留最新一份请求，旧的未处理请求直接被顶掉
        _pending = (apply, hide);
        if (_worker is null or { IsCompleted: true })
            _worker = RunAsync();
    }

    private async Task RunAsync()
    {
        var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            while (!cts.IsCancellationRequested && _pending is { } item)
            {
                _pending = null;

                if (item.Hide)
                {
                    if (_popup.IsOpen && IsRootVisible)
                    {
                        await PlayExitAsync(cts.Token);
                        if (_pending != null) continue; // 退场期间来了新请求，交给下一轮
                    }
                    item.Apply();
                    continue;
                }

                // 轮换：旧气泡还有可见内容才需要退场；首次弹出直接走入场
                if (_popup.IsOpen && IsRootVisible)
                {
                    await PlayExitAsync(cts.Token);
                    if (_pending != null) continue;
                }

                PrepareEnter();
                item.Apply();
                await Task.Delay(LayoutSettleMs, cts.Token);

                // 替换过程中又来了新请求：保持隐藏，下一轮直接换最新内容
                if (_pending != null) continue;

                await PlayEnterAsync(cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_disposed && _cts == cts) ResetVisual();
        }
        finally
        {
            if (_cts == cts) _cts = null;
            cts.Dispose();
        }
    }

    private bool IsRootVisible => _root.Opacity > 0.01;

    private void Stop(bool resetVisual)
    {
        var cts = _cts;
        _cts = null;
        _worker = null;
        cts?.Cancel();
        if (resetVisual) ResetVisual();
    }

    private void PrepareEnter()
    {
        if (_disposed) return;
        _root.Opacity = 0;
        _root.OpacityMask = null;
        _rootTranslate.X = 0;
        _rootTranslate.Y = SlidePx;
    }

    private async Task PlayExitAsync(CancellationToken token)
    {
        var startOpacity = _root.Opacity;
        var startY = _rootTranslate.Y;

        await AnimateAsync(ExitDuration, token, raw =>
        {
            var lift = EaseInOutSine(raw);
            _rootTranslate.Y = startY + (-SlidePx - startY) * lift;

            // 上半部分先渐变透明，透明区逐步向下扩，随后整块淡出
            var topFade = EaseInOutSine(Math.Clamp(raw / 0.65, 0, 1));
            var solidOffset = 0.45 + 0.35 * EaseOutCubic(Math.Clamp(raw / 0.9, 0, 1));
            _root.OpacityMask = CreateTopFadeMask(1 - topFade, solidOffset);

            var fade = 1 - EaseInQuad(Math.Clamp((raw - 0.42) / 0.58, 0, 1));
            _root.Opacity = startOpacity * fade;
        });

        if (_disposed) return;
        token.ThrowIfCancellationRequested();
        _root.Opacity = 0;
        _root.OpacityMask = null;
        _rootTranslate.Y = -SlidePx;
    }

    private async Task PlayEnterAsync(CancellationToken token)
    {
        var startOpacity = _root.Opacity;
        var startY = _rootTranslate.Y;

        await AnimateAsync(EnterDuration, token, raw =>
        {
            var eased = EaseOutCubic(raw);
            _root.Opacity = startOpacity + (1 - startOpacity) * Math.Clamp(raw / 0.6, 0, 1);
            _rootTranslate.Y = startY * (1 - eased);
        });

        if (_disposed) return;
        token.ThrowIfCancellationRequested();
        _root.Opacity = 1;
        _root.OpacityMask = null;
        _rootTranslate.X = 0;
        _rootTranslate.Y = 0;
    }

    private void ResetVisual()
    {
        if (_disposed) return;
        _root.Opacity = 1;
        _root.OpacityMask = null;
        _rootTranslate.X = 0;
        _rootTranslate.Y = 0;
    }

    private static async Task AnimateAsync(TimeSpan duration, CancellationToken token, Action<double> apply)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var raw = Math.Clamp(watch.Elapsed.TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
            apply(raw);
            if (raw >= 1) break;
            await Task.Delay(16, token);
        }
    }

    private static IBrush CreateTopFadeMask(double topAlpha, double solidOffset)
    {
        var alpha = (byte)Math.Round(255 * Math.Clamp(topAlpha, 0, 1));
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 255, 255, 255), 0));
        brush.GradientStops.Add(new GradientStop(Colors.White, Math.Clamp(solidOffset, 0.01, 1)));
        brush.GradientStops.Add(new GradientStop(Colors.White, 1));
        return brush;
    }

    private static double EaseOutCubic(double t) => 1 - Math.Pow(1 - t, 3);

    private static double EaseInOutSine(double t) => -(Math.Cos(Math.PI * t) - 1) / 2;

    private static double EaseInQuad(double t) => t * t;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop(resetVisual: false);
        _pending = null;
    }
}
