using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace yopet.Platform;

/// <summary>
/// 滚动条「滚动时淡入、停手淡出」的行为 —— 从 App 入口拆出的平台 UI 适配器。
/// 第一次需要时缓存 ScrollBar 引用，之后只写两个属性，避免滚动高频路径反复遍历视觉树。
/// </summary>
internal sealed class ScrollFadeBehavior
{
    private static readonly ConditionalWeakTable<ScrollViewer, ScrollFadeBehavior> Instances = new();

    private readonly ScrollViewer _scroll;
    private readonly DispatcherTimer _timer;
    private ScrollBar[] _bars = [];

    public static void Attach(ScrollViewer scroll)
    {
        if (Instances.TryGetValue(scroll, out _)) return;
        Instances.Add(scroll, new ScrollFadeBehavior(scroll));
    }

    private ScrollFadeBehavior(ScrollViewer scroll)
    {
        _scroll = scroll;
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(700),
        };
        _timer.Tick += (_, _) => Hide();

        scroll.AllowAutoHide = false;
        scroll.ScrollChanged += OnScrollChanged;
        scroll.PointerExited += (_, _) => Hide();
        scroll.Loaded += (_, _) => RefreshBars();

        Dispatcher.UIThread.Post(Hide, DispatcherPriority.Loaded);
    }

    private void RefreshBars()
    {
        _bars = _scroll.GetVisualDescendants()
            .OfType<ScrollBar>()
            .ToArray();
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (!_scroll.IsPointerOver) return;
        if (e.OffsetDelta.X == 0 && e.OffsetDelta.Y == 0) return;
        Show();
    }

    private void SetBars(double opacity, bool hitTest)
    {
        if (_bars.Length == 0) RefreshBars();
        foreach (var bar in _bars)
        {
            bar.Opacity = opacity;
            bar.IsHitTestVisible = hitTest;
        }
    }

    private void Hide()
    {
        _timer.Stop();
        SetBars(0, false);
    }

    private void Show()
    {
        SetBars(1, true);
        _timer.Stop();
        _timer.Start();
    }
}
