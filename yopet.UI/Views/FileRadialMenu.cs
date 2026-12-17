using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using yopet.Core.Models;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>
/// 文件拖放时弹出的扇形菜单：选项以胶囊形式沿宠物右侧的圆弧自上而下排开，
/// 从第 1 项开始依次优雅弹出。
/// </summary>
public class FileRadialMenu : Window
{
    private readonly List<FileActionConfig> _actions;
    private readonly PixelPoint _anchorCenter;
    private readonly List<RadialMenuItemView> _items = [];
    private readonly bool[] _itemReady = [];
    private readonly List<double> _itemAngle = [];
    private readonly List<double> _popProgress = [];
    private readonly List<double> _floatOffset = [];
    private readonly List<double> _hoverScale = [];
    private RadialMenuTipView? _tipCard;
    private DispatcherTimer? _cursorTimer;
    private DispatcherTimer? _floatTimer;
    private readonly Action<FileActionConfig>? _onActivate;
    private bool _closed;
    private int _hoveredIndex = -1;
    private int _activatedIndex = -1; // 防止重复激活
    private double _winW;
    private double _winH;
    private double _radius;
    private double _itemWidth;
    private double _itemHeight;

    private const double TipWidth = 120;
    private const double TipHeight = 56;
    private const double FanStepDeg = 27;        // 相邻选项的夹角
    private const double FanMaxSpanDeg = 132;    // 最多张开的角度
    private const double MinRadius = 150;
    private const double InwardPopDistance = 52; // 从宠物中心向外滑出的距离
    private const int ItemStaggerMs = 60;        // 从第 1 项开始的逐项延迟
    private const int ItemPopDurationMs = 300;
    private const double FloatAmplitude = 2.2;

    private FileRadialMenu(List<FileActionConfig> actions, PixelPoint anchorCenter, Action<FileActionConfig>? onActivate)
    {
        _actions = actions;
        _anchorCenter = anchorCenter;
        _onActivate = onActivate;

        var count = actions.Count;
        _itemWidth = 94;
        _itemHeight = 38;

        // 沿右侧圆弧排布：角度从上方(-span/2)扫到下方(+span/2)，第 1 项在最上面
        var spanDeg = count > 1 ? Math.Min(FanMaxSpanDeg, FanStepDeg * (count - 1)) : 0;
        var stepDeg = count > 1 ? spanDeg / (count - 1) : 0;
        var stepRad = stepDeg * Math.PI / 180;
        // 半径至少保证相邻胶囊在切向留出间隙
        var requiredRadius = count > 1
            ? (_itemHeight + 12) / (2 * Math.Sin(stepRad / 2))
            : 0;
        _radius = Math.Max(MinRadius, requiredRadius);

        var halfW = 0.0;
        var halfH = 0.0;
        var angles = new double[count];
        for (var i = 0; i < count; i++)
        {
            var angle = count > 1 ? (-spanDeg / 2 + i * stepDeg) * Math.PI / 180 : 0;
            angles[i] = angle;
            var dx = _radius * Math.Cos(angle);
            var dy = _radius * Math.Sin(angle);
            // 胶囊沿径向朝外，旋转后的包围盒半宽/半高
            var hx = Math.Abs(Math.Cos(angle)) * _itemWidth / 2 + Math.Abs(Math.Sin(angle)) * _itemHeight / 2;
            var hy = Math.Abs(Math.Sin(angle)) * _itemWidth / 2 + Math.Abs(Math.Cos(angle)) * _itemHeight / 2;
            halfW = Math.Max(halfW, Math.Abs(dx) + hx);
            halfH = Math.Max(halfH, Math.Abs(dy) + hy);
        }

        _winW = Math.Max(240, 2 * (halfW + 18));
        _winH = Math.Max(240, 2 * (halfH + 18));

        Title = "";
        Width = _winW;
        Height = _winH;
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Topmost = true;
        Opacity = 0;
        DragDrop.SetAllowDrop(this, true);

        var scaling = this.RenderScaling;
        Position = new PixelPoint(
            _anchorCenter.X - (int)(_winW * scaling / 2),
            _anchorCenter.Y - (int)(_winH * scaling / 2));

        var canvas = new Canvas { Width = _winW, Height = _winH };
        DragDrop.SetAllowDrop(canvas, true);
        Content = canvas;

        var centerX = _winW / 2;
        var centerY = _winH / 2;

        for (var i = 0; i < count; i++)
        {
            var action = actions[i];
            var angle = angles[i];
            var cx = centerX + _radius * Math.Cos(angle);
            var cy = centerY + _radius * Math.Sin(angle);

            var item = new RadialMenuItemView
            {
                Width = _itemWidth,
                Height = _itemHeight,
                Cursor = new Cursor(StandardCursorType.Hand),
                Opacity = 0,
                RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                ItemName = YopetIcons.DisplayText(action.Name),
                Icon = YopetIcons.Create(action.Emoji, 16),
            };

            Canvas.SetLeft(item, cx - _itemWidth / 2);
            Canvas.SetTop(item, cy - _itemHeight / 2);
            canvas.Children.Add(item);
            _items.Add(item);
            _itemAngle.Add(angle);
            _popProgress.Add(0);
            _floatOffset.Add(0);
            _hoverScale.Add(1);
        }

        _itemReady = new bool[_items.Count];
        for (var i = 0; i < _items.Count; i++) ApplyTransform(i);

        // 悬停在某个选项上时，在宠物附近显示功能说明
        _tipCard = new RadialMenuTipView
        {
            Width = TipWidth,
            Height = TipHeight,
            ZIndex = 20,
            IsHitTestVisible = false,
        };

        Canvas.SetLeft(_tipCard, centerX - TipWidth / 2);
        Canvas.SetTop(_tipCard, centerY - TipHeight / 2);
        canvas.Children.Add(_tipCard);

        void HandleDragOver(DragEventArgs e)
        {
            e.DragEffects = DragDropEffects.Copy;
            var pt = e.GetPosition(canvas);
            if (pt.X < 0 || pt.Y < 0 || pt.X > _winW || pt.Y > _winH)
            {
                HighlightNearest(new Point(-9999, -9999));
                return;
            }

            var idx = FindNearestIndex(pt);

            HighlightNearest(pt);

            // Ctrl + 悬浮 → 激活该选项（仅触发一次）
            if (idx >= 0 && idx != _activatedIndex && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                _activatedIndex = idx;
                if (!_closed) _onActivate?.Invoke(_actions[idx]);
            }
        }

        // 同时挂到窗口与内容控件上，避免不同平台/窗口的拖放事件落点差异
        AddHandler(DragDrop.DragOverEvent, (_, e) => HandleDragOver(e));
        canvas.AddHandler(DragDrop.DragOverEvent, (_, e) => HandleDragOver(e));

        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.DragEffects = DragDropEffects.Copy;
            var pt = e.GetPosition(canvas);
            var idx = FindNearestIndex(pt);
            if (idx >= 0 && idx < _actions.Count)
            {
                var files = await ReadFiles(e);
                if (files.Length > 0)
                {
                    // 先关菜单，再异步执行动作（避免动作中弹窗阻塞菜单关闭）
                    _closed = true;
                    var act = _actions[idx];
                    Close();
                    _ = Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        try { await act.ActionCallback!(files); }
                        catch { }
                    });
                    return;
                }
            }
            Close();
        });

        // 鼠标离开窗口时延迟关闭（300ms），如果在此期间 DragEnter 回来则取消关闭
        // 避免从 PetWindow 移到菜单时误关闭，同时确保取消拖放时能自动关
        CancellationTokenSource? leaveCts = null;
        AddHandler(DragDrop.DragLeaveEvent, (_, _) =>
        {
            leaveCts?.Cancel();
            leaveCts = new CancellationTokenSource();
            var token = leaveCts.Token;
            _ = Task.Delay(300, token).ContinueWith(_ =>
            {
                if (!token.IsCancellationRequested)
                    Dispatcher.UIThread.Post(Close);
            }, token);
        });
        AddHandler(DragDrop.DragEnterEvent, (_, _) =>
        {
            leaveCts?.Cancel();
        });

        Deactivated += (_, _) =>
        {
            StopCursorTracking();
            Close();
        };

        Closed += (_, _) =>
        {
            _closed = true;
            StopCursorTracking();
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };

        this.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(80) },
        };
    }

    public void Open()
    {
        Show();
        Opacity = 1;
        _ = AnimateItemsIn();
        StartCursorTracking();
    }

    // 从第 1 项开始，逐个沿径向从宠物中心滑出并带回弹放大
    private async Task AnimateItemsIn()
    {
        StartFloating();

        for (var i = 0; i < _items.Count; i++)
        {
            if (_closed) return;
            if (i > 0) await Task.Delay(ItemStaggerMs);
            if (_closed) return;
            _items[i].Opacity = 1;
            _ = AnimateItemIn(i);
        }
    }

    private async Task AnimateItemIn(int index)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!_closed)
        {
            var t = Math.Min(1, sw.Elapsed.TotalMilliseconds / ItemPopDurationMs);
            _popProgress[index] = t;
            ApplyTransform(index);
            if (t >= 1) break;
            await Task.Delay(16);
        }
        if (_closed) return;
        _popProgress[index] = 1;
        _itemReady[index] = true;
        ApplyTransform(index);
    }

    private static double EaseOutCubic(double t)
    {
        var u = 1 - t;
        return 1 - u * u * u;
    }

    private static double EaseOutBack(double t)
    {
        const double c1 = 1.70158;
        const double c3 = c1 + 1;
        var u = t - 1;
        return 1 + c3 * u * u * u + c1 * u * u;
    }

    /// <summary>按当前弹出进度/浮动偏移/悬停缩放，重算某一项的渲染变换。</summary>
    private void ApplyTransform(int index)
    {
        var item = _items[index];
        var angle = _itemAngle[index];
        var t = _popProgress[index];

        // 回弹缩放：0.35 → 1，略微过冲后回落
        var scale = 0.35 + (1 - 0.35) * EaseOutBack(t);
        scale *= _hoverScale[index];

        // 从宠物中心方向滑入：起点向圆心内收，终点归位
        var back = (1 - EaseOutCubic(t)) * InwardPopDistance;
        var popX = -Math.Cos(angle) * back;
        var popY = -Math.Sin(angle) * back + _floatOffset[index];

        item.RenderTransform = new TransformGroup
        {
            Children = new Transforms
            {
                new RotateTransform(angle * 180 / Math.PI),
                new ScaleTransform(scale, scale),
                new TranslateTransform(popX, popY),
            }
        };
    }

    private void StartFloating()
    {
        _floatTimer?.Stop();
        _floatTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        var startTime = DateTime.UtcNow;
        _floatTimer.Tick += (_, _) =>
        {
            if (_closed) return;
            var t = (DateTime.UtcNow - startTime).TotalSeconds;
            for (var i = 0; i < _items.Count; i++)
            {
                if (!_itemReady[i]) continue;
                var phase = t * 2 * Math.PI / 1.8 + i * Math.PI / 3;
                _floatOffset[i] = Math.Sin(phase) * FloatAmplitude;
                ApplyTransform(i);
            }
        };
        _floatTimer.Start();
    }

    private void HighlightNearest(Point pt)
    {
        var idx = FindNearestIndex(pt);
        if (idx == _hoveredIndex) return;

        if (_hoveredIndex >= 0 && _hoveredIndex < _items.Count)
        {
            _items[_hoveredIndex].IsHighlighted = false;
            _hoverScale[_hoveredIndex] = 1;
            ApplyTransform(_hoveredIndex);
        }

        if (idx >= 0 && idx < _items.Count)
        {
            _items[idx].IsHighlighted = true;
            _hoverScale[idx] = 1.07;
            ApplyTransform(idx);
        }
        _hoveredIndex = idx;
        UpdateTip(idx);
    }

    private void UpdateTip(int idx)
    {
        if (_tipCard == null) return;

        if (idx < 0 || idx >= _actions.Count || idx >= _items.Count)
        {
            _tipCard.IsVisible = false;
            return;
        }

        var action = _actions[idx];
        _tipCard.Title = YopetIcons.DisplayText(action.Name);
        _tipCard.Detail = action.Description ?? "";
        _tipCard.IsVisible = true;
    }

    private int FindNearestIndex(Point pt)
    {
        var best = -1;
        var bestDist = double.MaxValue;
        for (var i = 0; i < _items.Count; i++)
        {
            var cx = Canvas.GetLeft(_items[i]) + _itemWidth / 2;
            var cy = Canvas.GetTop(_items[i]) + _itemHeight / 2;
            var dx = pt.X - cx;
            var dy = pt.Y - cy;
            var dist = dx * dx + dy * dy;
            if (dist < bestDist) { bestDist = dist; best = i; }
        }

        var threshold = _itemWidth * 0.62;
        return bestDist <= threshold * threshold ? best : -1;
    }

    private static Task<string[]> ReadFiles(DragEventArgs e)
    {
        try
        {
            var items = e.DataTransfer?.TryGetFiles();
            if (items != null) return Task.FromResult(items.Select(i => i.Path.LocalPath).ToArray());
        }
        catch { }
        return Task.FromResult(Array.Empty<string>());
    }

    public static void ShowDuringDrag(Window owner, List<FileActionConfig> actions, PixelPoint anchorCenter, Action<FileActionConfig>? onActivate = null)
    {
        if (actions.Count == 0) return;
        var menu = new FileRadialMenu(actions, anchorCenter, onActivate);
        menu.Open();
    }

    // 原生拖放过程中部分环境下 DragOver 不会触发视觉更新；
    // 因此额外用系统光标位置定时刷新悬停项，保证 tips 实时显示。
    private void StartCursorTracking()
    {
        if (!OperatingSystem.IsWindows() || _cursorTimer != null) return;

        _cursorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _cursorTimer.Tick += (_, _) =>
        {
            if (_closed || !IsVisible) return;

            try
            {
                if (!GetCursorPos(out var screenPoint)) return;
                var pt = this.PointToClient(new PixelPoint(screenPoint.X, screenPoint.Y));

                if (pt.X < 0 || pt.Y < 0 || pt.X > _winW || pt.Y > _winH)
                {
                    // 光标不在菜单内：清除高亮并隐藏说明
                    HighlightNearest(new Point(-9999, -9999));
                    return;
                }

                HighlightNearest(pt);
            }
            catch
            {
                // 窗口正在关闭/句柄失效时忽略
            }
        };
        _cursorTimer.Start();
    }

    private void StopCursorTracking()
    {
        _cursorTimer?.Stop();
        _cursorTimer = null;
        _floatTimer?.Stop();
        _floatTimer = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);
}

