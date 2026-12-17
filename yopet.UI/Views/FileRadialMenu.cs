using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using yopet.Core.Models;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>
/// 文件拖放时弹出的扇形菜单：选项以胶囊形式贴着宠物一侧沿圆弧排开，从第 1 项开始依次弹出。
/// 贴近屏幕边缘时自动换边/整条偏转；选项较多时分页展示，把文件拖到收起的一端会自动翻页。
/// </summary>
public class FileRadialMenu : Window
{
    private readonly List<FileActionConfig> _actions;
    private readonly PixelPoint _anchorCenter;
    private readonly List<RadialMenuItemView> _items = [];
    private readonly List<double> _itemAngle = [];      // 相对宠物中心的径向方向（弧度）
    private readonly List<double> _itemRotation = [];   // 胶囊自身旋转（弧度，保持文字正向可读）
    private readonly List<double> _popProgress = [];    // 0 = 收起，1 = 展开
    private readonly List<double> _floatOffset = [];
    private readonly List<double> _hoverScale = [];
    private readonly bool[] _itemReady;
    private RadialMenuTipView? _tipCard;
    private Border? _prevBadge;
    private Border? _nextBadge;
    private Point _prevBadgePos;
    private Point _nextBadgePos;
    private int _hoveredBadge; // 0 = 无，1 = 上一页，2 = 下一页
    private DispatcherTimer? _cursorTimer;
    private DispatcherTimer? _floatTimer;
    private readonly Action<FileActionConfig>? _onActivate;
    private bool _closed;
    private int _hoveredIndex = -1;
    private int _activatedIndex = -1; // 防止重复激活
    private int _pageStart;
    private int _pageGen;
    private DateTime _lastPageSwitch = DateTime.MinValue;

    private double _winW;
    private double _winH;
    private double _centerX;
    private double _centerY;
    private double _fanX;       // 扇形圆心（宠物中心 + 贴边平移量）在窗口内的坐标
    private double _fanY;
    private double _offsetX;    // 贴边时整条扇形的平移量
    private double _offsetY;
    private double _radius;
    private double _baseAngle; // 扇形朝右 = 0，朝左 = π
    private double _facing = 1; // 扇形的排布方向：+1 = 沿屏幕角度递增，-1 = 递减（由朝向自动决定）
    private double _stepRad;
    private double _halfSpan;

    private const double ItemWidth = 88;
    private const double ItemHeight = 32;
    private const int PageSize = 5;              // 每页最多展示的选项数
    private const double FanStepDeg = 22;        // 相邻选项的夹角
    private const double MinRadius = 120;
    private const double InwardPopDistance = 40; // 弹出时从宠物中心向外滑出的距离
    private const int ItemStaggerMs = 55;        // 从第 1 项开始的逐项延迟
    private const int ItemPopDurationMs = 280;
    private const int PageCollapseMs = 130;
    private const int PageSwitchCooldownMs = 240;
    private const double FloatAmplitude = 1.8;
    private const double TipWidth = 120;
    private const double TipHeight = 56;
    private const double EdgePad = 12;
    private const double BadgeSize = ItemHeight;  // 翻页提示圆点直径与选项高度一致
    private const double BadgeHitRadius = 24;     // 光标靠近该半径内即触发翻页
    private const double BadgeExtra = 16;         // 翻页圆点比选项更向外偏一点，避免和末尾胶囊重叠

    private FileRadialMenu(List<FileActionConfig> actions, PixelPoint anchorCenter, Action<FileActionConfig>? onActivate)
    {
        _actions = actions;
        _anchorCenter = anchorCenter;
        _onActivate = onActivate;

        var count = actions.Count;
        var slotCount = Math.Min(count, PageSize);
        _stepRad = FanStepDeg * Math.PI / 180;
        _halfSpan = slotCount > 1 ? _stepRad * (slotCount - 1) / 2 : 0;

        // 胶囊保持水平，沿弧线排开；半径取能保证相邻胶囊互不重叠的最小值
        var radius = MinRadius;
        if (slotCount > 1)
        {
            while (radius < 360 && !SlotsSeparated(radius, slotCount)) radius += 2;
        }
        _radius = radius;

        var scaling = Math.Max(0.5, this.RenderScaling);
        var paged = count > PageSize;
        ChooseDirection(scaling, slotCount, paged);

        // 计算窗口包围盒：以宠物中心为原点，覆盖所有槽位（含贴边时的整体平移）、翻页圆点与说明卡
        const double WinPad = 22;
        var (fMinX, fMaxX, fMinY, fMaxY) = FanBounds(_baseAngle, _facing, slotCount, paged);
        fMinX += _offsetX; fMaxX += _offsetX; fMinY += _offsetY; fMaxY += _offsetY;
        var contentMinX = Math.Min(fMinX, -TipWidth / 2 - 8);
        var contentMaxX = Math.Max(fMaxX, TipWidth / 2 + 8);
        var contentMinY = Math.Min(fMinY, -TipHeight / 2 - 8);
        var contentMaxY = Math.Max(fMaxY, TipHeight / 2 + 8);
        var contentW = contentMaxX - contentMinX + 2 * WinPad;
        var contentH = contentMaxY - contentMinY + 2 * WinPad;
        _winW = Math.Max(220, contentW);
        _winH = Math.Max(220, contentH);
        _centerX = -contentMinX + WinPad + (_winW - contentW) / 2;
        _centerY = -contentMinY + WinPad + (_winH - contentH) / 2;
        _fanX = _centerX + _offsetX;
        _fanY = _centerY + _offsetY;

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

        Position = new PixelPoint(
            _anchorCenter.X - (int)Math.Round(_centerX * scaling),
            _anchorCenter.Y - (int)Math.Round(_centerY * scaling));

        var canvas = new Canvas { Width = _winW, Height = _winH };
        DragDrop.SetAllowDrop(canvas, true);
        Content = canvas;

        for (var i = 0; i < count; i++)
        {
            var action = actions[i];
            var slot = i % PageSize;
            var angle = SlotAngle(slot);
            var cx = _fanX + _radius * Math.Cos(angle);
            var cy = _fanY + _radius * Math.Sin(angle);

            var item = new RadialMenuItemView
            {
                Width = ItemWidth,
                Height = ItemHeight,
                Cursor = new Cursor(StandardCursorType.Hand),
                Opacity = 0,
                RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                ItemName = YopetIcons.DisplayText(action.Name),
                Icon = YopetIcons.Create(action.Emoji, 15),
            };

            Canvas.SetLeft(item, cx - ItemWidth / 2);
            Canvas.SetTop(item, cy - ItemHeight / 2);
            canvas.Children.Add(item);
            _items.Add(item);
            _itemAngle.Add(angle);
            _itemRotation.Add(SlotRotation(slot));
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

        Canvas.SetLeft(_tipCard, _centerX - TipWidth / 2);
        Canvas.SetTop(_tipCard, _centerY - TipHeight / 2);
        canvas.Children.Add(_tipCard);

        // 可翻页的一端放一个带方向箭头的小圆点
        if (paged)
        {
            CreatePageBadges(canvas);
        }

        void HandleDragOver(DragEventArgs e)
        {
            e.DragEffects = DragDropEffects.Copy;
            var pt = e.GetPosition(canvas);
            if (pt.X < 0 || pt.Y < 0 || pt.X > _winW || pt.Y > _winH)
            {
                UpdateHover(new Point(-9999, -9999));
                return;
            }

            UpdateHover(pt);

            // Ctrl + 悬浮 → 激活该选项（仅触发一次）
            var idx = _hoveredIndex;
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

    // ── 布局：方向与圆弧 ──

    /// <summary>
    /// 根据宠物在屏幕工作区中的位置决定扇形朝左还是朝右；
    /// 贴在屏幕角落时把整条扇形往屏幕内侧平移，保证全部选项完整可见、互不遮挡。
    /// </summary>
    private void ChooseDirection(double scaling, int slotCount, bool paged)
    {
        _baseAngle = 0;
        _facing = 1;

        PixelRect? work = null;
        try
        {
            var screen = Screens?.ScreenFromPoint(_anchorCenter) ?? Screens?.Primary;
            if (screen != null) work = screen.WorkingArea;
        }
        catch { }
        if (work is not { } area) return;

        var spaceRight = (area.Right - _anchorCenter.X) / scaling - EdgePad;
        var spaceLeft = (_anchorCenter.X - area.X) / scaling - EdgePad;
        var spaceTop = (_anchorCenter.Y - area.Y) / scaling - EdgePad;
        var spaceBottom = (area.Bottom - _anchorCenter.Y) / scaling - EdgePad;

        // 1) 选边：默认朝右；右边放不下且左边更宽时翻到左侧
        var need = _radius + ItemWidth / 2 + 4;
        if (spaceRight < need && spaceLeft > spaceRight)
        {
            _baseAngle = Math.PI;
            _facing = -1;
        }

        // 2) 贴边整体平移：不再把扇形转歪，而是把整条扇形往屏幕内侧推，
        //    这样四个角落也能完整落在屏幕内，且胶囊之间的间距保持不变、不会互相遮挡
        var (minX, maxX, minY, maxY) = FanBounds(_baseAngle, _facing, slotCount, paged);
        var allowMinX = -spaceLeft;
        var allowMaxX = spaceRight;
        var allowMinY = -spaceTop;
        var allowMaxY = spaceBottom;
        if (minX < allowMinX) _offsetX = allowMinX - minX;
        else if (maxX > allowMaxX) _offsetX = allowMaxX - maxX;
        if (minY < allowMinY) _offsetY = allowMinY - minY;
        else if (maxY > allowMaxY) _offsetY = allowMaxY - maxY;
    }

    /// <summary>扇形所有槽位（含两端翻页圆点）相对宠物中心的包围盒。</summary>
    private (double MinX, double MaxX, double MinY, double MaxY) FanBounds(double baseRad, double facing, int slotCount, bool paged)
    {
        double minX = double.MaxValue, maxX = double.MinValue;
        double minY = double.MaxValue, maxY = double.MinValue;
        for (var k = 0; k < (paged ? slotCount + 2 : slotCount); k++)
        {
            var slot = paged ? k - 1 : k;
            var a = baseRad + facing * (-_halfSpan + slot * _stepRad);
            var isBadge = slot < 0 || slot >= slotCount;
            var r = isBadge ? _radius + BadgeExtra : _radius;
            var x = r * Math.Cos(a);
            var y = r * Math.Sin(a);
            var hx = isBadge ? BadgeSize / 2 + 2 : ItemWidth / 2;
            var hy = isBadge ? BadgeSize / 2 + 2 : ItemHeight / 2;
            minX = Math.Min(minX, x - hx);
            maxX = Math.Max(maxX, x + hx);
            minY = Math.Min(minY, y - hy);
            maxY = Math.Max(maxY, y + hy);
        }
        return (minX, maxX, minY, maxY);
    }

    /// <summary>水平胶囊按弧线排布时，相邻两项是否已互不重叠（横向或纵向任一方向留出空隙即可）。</summary>
    private bool SlotsSeparated(double radius, int slotCount)
    {
        for (var s = 0; s < slotCount - 1; s++)
        {
            var a1 = -_halfSpan + s * _stepRad;
            var a2 = a1 + _stepRad;
            var dx = Math.Abs(radius * (Math.Cos(a2) - Math.Cos(a1)));
            var dy = Math.Abs(radius * (Math.Sin(a2) - Math.Sin(a1)));
            if (dy < ItemHeight + 6 && dx < ItemWidth + 6) return false;
        }
        return true;
    }

    private double SlotLocalAngle(int slot) => -_halfSpan + slot * _stepRad;

    // ── 翻页提示圆点 ──

    private void CreatePageBadges(Canvas canvas)
    {
        _prevBadgePos = BadgeCenter(-1);
        _nextBadgePos = BadgeCenter(PageSize);
        _prevBadge = CreateBadge(_prevBadgePos, BadgeArrowDegrees(-1));
        _nextBadge = CreateBadge(_nextBadgePos, BadgeArrowDegrees(PageSize));
        canvas.Children.Add(_prevBadge);
        canvas.Children.Add(_nextBadge);
        UpdateBadges();
    }

    private Point BadgeCenter(int slot)
    {
        var angle = SlotAngle(slot);
        var r = _radius + BadgeExtra;
        return new Point(_fanX + r * Math.Cos(angle), _fanY + r * Math.Sin(angle));
    }

    /// <summary>圆点内箭头沿圆弧切线；上一页圆点反向指。</summary>
    private double BadgeArrowDegrees(int slot)
    {
        var angle = SlotAngle(slot);
        var forwardDeg = angle * 180 / Math.PI + (_facing > 0 ? 90 : -90);
        return slot < 0 ? forwardDeg + 180 : forwardDeg;
    }

    private static Border CreateBadge(Point pos, double arrowDeg)
    {
        // 悬停高亮层，风格与选项胶囊一致
        var highlight = new Border
        {
            CornerRadius = new CornerRadius(BadgeSize / 2),
            Margin = new Thickness(-1),
            Opacity = 0,
            IsHitTestVisible = false,
        };
        ArcTokens.Bind(highlight, Border.BackgroundProperty, ArcDesignTokenKind.AccentSubtle);

        // 箭头画在以 (8,8) 为对称中心的 16x16 画布上，再整体缩放到 13x13 并旋转，
        // 旋转轴心正好是箭头包围盒中心，任何角度都稳稳居中；尺寸也收敛得更秀气
        var chevron = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 5.75,3.5 L 10.25,8 L 5.75,12.5"),
            StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        };
        ArcTokens.Bind(chevron, Avalonia.Controls.Shapes.Shape.StrokeProperty, ArcDesignTokenKind.Foreground);
        var arrowCanvas = new Canvas { Width = 16, Height = 16 };
        arrowCanvas.Children.Add(chevron);

        var arrow = new Viewbox
        {
            Width = 13,
            Height = 13,
            Child = arrowCanvas,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RenderTransform = new RotateTransform(arrowDeg),
            IsHitTestVisible = false,
        };

        var grid = new Grid();
        grid.Children.Add(highlight);
        grid.Children.Add(arrow);

        var badge = new Border
        {
            Width = BadgeSize,
            Height = BadgeSize,
            CornerRadius = new CornerRadius(BadgeSize / 2),
            BorderThickness = new Thickness(1),
            Child = grid,
            Opacity = 0,
            IsHitTestVisible = false,
            ZIndex = 15,
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RenderTransform = new ScaleTransform(0.6, 0.6),
            Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(140) },
            },
        };
        // 与选项胶囊使用同一套底色/描边 token
        ArcTokens.Bind(badge, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(badge, Border.BorderBrushProperty, ArcDesignTokenKind.Border);

        Canvas.SetLeft(badge, pos.X - BadgeSize / 2);
        Canvas.SetTop(badge, pos.Y - BadgeSize / 2);
        return badge;
    }

    /// <summary>只有还能往前/往后翻页的一端才显示圆点。</summary>
    private void UpdateBadges()
    {
        if (_prevBadge == null || _nextBadge == null) return;
        var hasPrev = _pageStart > 0;
        var hasNext = _pageStart + PageSize < _actions.Count;
        ApplyBadgeVisual(_prevBadge, hasPrev, _hoveredBadge == 1);
        ApplyBadgeVisual(_nextBadge, hasNext, _hoveredBadge == 2);
    }

    private static void ApplyBadgeVisual(Border badge, bool visible, bool hover)
    {
        badge.Opacity = visible ? 1 : 0;
        if (badge.Child is Grid g && g.Children.Count > 0 && g.Children[0] is Border hl)
            hl.Opacity = visible && hover ? 1 : 0;
        var s = visible ? (hover ? 1.14 : 1.0) : 0.6;
        badge.RenderTransform = new ScaleTransform(s, s);
    }

    private void UpdateBadgeHover(int badge)
    {
        if (badge == _hoveredBadge) return;
        _hoveredBadge = badge;
        UpdateBadges();
    }

    /// <summary>光标是否落在可翻页的圆点上：1 = 上一页，2 = 下一页，0 = 无。</summary>
    private int FindBadgeAt(Point pt)
    {
        if (_prevBadge == null || _nextBadge == null) return 0;
        if (_pageStart > 0 && InBadge(pt, _prevBadgePos)) return 1;
        if (_pageStart + PageSize < _actions.Count && InBadge(pt, _nextBadgePos)) return 2;
        return 0;
    }

    private static bool InBadge(Point pt, Point center)
    {
        var dx = pt.X - center.X;
        var dy = pt.Y - center.Y;
        return dx * dx + dy * dy <= BadgeHitRadius * BadgeHitRadius;
    }

    /// <summary>选项相对宠物中心的径向方向。</summary>
    private double SlotAngle(int slot) => _baseAngle + _facing * SlotLocalAngle(slot);

    /// <summary>胶囊自身不旋转：位置沿弧线走，文字始终保持水平正向，方便拖拽时阅读。</summary>
    private double SlotRotation(int slot) => 0;

    // ── 展开 / 收起 / 翻页 ──

    public void Open()
    {
        Show();
        Opacity = 1;
        var gen = ++_pageGen;
        _ = ExpandPageAsync(gen, 1);
        StartFloating();
        StartCursorTracking();
    }

    /// <summary>
    /// 依次沿径向弹出当前页选项。direction = 1 时按槽位从第 1 项到最后一项弹出；
    /// direction = -1（从后一页返回前一页）时反向，从末尾槽位开始往回弹，符合翻页方向。
    /// </summary>
    private async Task ExpandPageAsync(int gen, int direction)
    {
        var start = _pageStart;
        var end = Math.Min(_actions.Count, start + PageSize);
        var n = end - start;
        for (var k = 0; k < n; k++)
        {
            var i = direction >= 0 ? start + k : end - 1 - k;
            if (_closed || gen != _pageGen) return;
            if (k > 0) await Task.Delay(ItemStaggerMs);
            if (_closed || gen != _pageGen) return;
            _ = PopInAsync(i, gen);
        }
    }

    private async Task PopInAsync(int index, int gen)
    {
        var sw = Stopwatch.StartNew();
        while (!_closed && gen == _pageGen)
        {
            var t = Math.Min(1, sw.Elapsed.TotalMilliseconds / ItemPopDurationMs);
            _popProgress[index] = t;
            ApplyTransform(index);
            if (t >= 1) break;
            await Task.Delay(16);
        }
        if (!_closed && gen == _pageGen && _popProgress[index] >= 1)
        {
            _itemReady[index] = true;
            ApplyTransform(index);
        }
    }

    private async Task CollapsePageAsync(int start, int end, int gen)
    {
        for (var i = start; i < end; i++) _itemReady[i] = false;
        var sw = Stopwatch.StartNew();
        while (!_closed && gen == _pageGen)
        {
            var t = Math.Min(1, sw.Elapsed.TotalMilliseconds / PageCollapseMs);
            var p = 1 - EaseOutCubic(t);
            for (var i = start; i < end; i++)
            {
                _popProgress[i] = p;
                ApplyTransform(i);
            }
            if (t >= 1) break;
            await Task.Delay(16);
        }
        if (!_closed && gen == _pageGen)
        {
            for (var i = start; i < end; i++)
            {
                _popProgress[i] = 0;
                _items[i].Opacity = 0;
            }
        }
    }

    private async Task TransitionPageAsync(int oldStart, int oldEnd, int gen, int direction)
    {
        await CollapsePageAsync(oldStart, oldEnd, gen);
        if (_closed || gen != _pageGen) return;
        await ExpandPageAsync(gen, direction);
    }

    private void SwitchPage(int newStart)
    {
        if (newStart < 0 || newStart >= _actions.Count || newStart == _pageStart) return;
        var now = DateTime.UtcNow;
        if ((now - _lastPageSwitch).TotalMilliseconds < PageSwitchCooldownMs) return;
        _lastPageSwitch = now;

        if (_hoveredIndex >= 0 && _hoveredIndex < _items.Count)
        {
            _items[_hoveredIndex].IsHighlighted = false;
            _hoverScale[_hoveredIndex] = 1;
        }
        _hoveredIndex = -1;
        _hoveredBadge = 0;
        UpdateTip(-1);

        var oldStart = _pageStart;
        var oldEnd = Math.Min(_actions.Count, _pageStart + PageSize);
        _pageStart = newStart;
        UpdateBadges();
        var gen = ++_pageGen;

        // 先收回当前页，再按翻页方向展开新一页
        var direction = newStart > oldStart ? 1 : -1;
        _ = TransitionPageAsync(oldStart, oldEnd, gen, direction);
    }

    /// <summary>文件被拖到当前页收起的一端（翻页圆点附近或更外侧）时翻页。</summary>
    private void TryPageByCursor(Point pt)
    {
        if (_actions.Count <= PageSize) return;

        if (FindBadgeAt(pt) == 1)
        {
            if (_pageStart > 0) SwitchPage(_pageStart - PageSize);
            return;
        }
        if (FindBadgeAt(pt) == 2)
        {
            if (_pageStart + PageSize < _actions.Count) SwitchPage(_pageStart + PageSize);
            return;
        }

        var dx = pt.X - _fanX;
        var dy = pt.Y - _fanY;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < _radius * 0.45 || dist > _radius * 1.65) return;

        var local = Math.Atan2(dy, dx) - _baseAngle;
        while (local > Math.PI) local -= 2 * Math.PI;
        while (local <= -Math.PI) local += 2 * Math.PI;
        var v = local * _facing; // 还原成「视觉角度」：正 = 偏下

        var minV = -_halfSpan;
        var maxV = _halfSpan;
        if (v > maxV + _stepRad * 0.72)
        {
            if (_pageStart + PageSize < _actions.Count) SwitchPage(_pageStart + PageSize);
        }
        else if (v < minV - _stepRad * 0.72)
        {
            if (_pageStart > 0) SwitchPage(_pageStart - PageSize);
        }
    }

    // ── 渲染 ──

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
        var rot = _itemRotation[index];
        var t = _popProgress[index];

        // 回弹缩放：0.4 → 1，略微过冲后回落
        var scale = 0.4 + 0.6 * EaseOutBack(t);
        scale *= _hoverScale[index];

        // 从宠物中心方向滑出：起点向圆心内收，终点归位
        var back = (1 - EaseOutCubic(t)) * InwardPopDistance;
        var popX = -Math.Cos(angle) * back;
        var popY = -Math.Sin(angle) * back + _floatOffset[index] * t;

        item.Opacity = Math.Min(1, t * 3);
        item.RenderTransform = new TransformGroup
        {
            Children = new Transforms
            {
                new RotateTransform(rot * 180 / Math.PI),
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
            var start = _pageStart;
            var end = Math.Min(_actions.Count, start + PageSize);
            for (var i = start; i < end; i++)
            {
                if (!_itemReady[i]) continue;
                var phase = t * 2 * Math.PI / 1.8 + i * Math.PI / 3;
                _floatOffset[i] = Math.Sin(phase) * FloatAmplitude;
                ApplyTransform(i);
            }
        };
        _floatTimer.Start();
    }

    private void UpdateHover(Point pt)
    {
        var idx = FindNearestIndex(pt);
        HighlightNearest(idx);
        var badge = idx < 0 ? FindBadgeAt(pt) : 0;
        UpdateBadgeHover(badge);
        if (idx < 0) TryPageByCursor(pt);
    }

    private void HighlightNearest(int idx)
    {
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
            _hoverScale[idx] = 1.06;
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

    /// <summary>把光标坐标反旋转到每个胶囊的本地坐标里，做椭圆命中检测，只考虑当前页。</summary>
    private int FindNearestIndex(Point pt)
    {
        var best = -1;
        var bestScore = double.MaxValue;
        var start = _pageStart;
        var end = Math.Min(_actions.Count, start + PageSize);
        for (var i = start; i < end; i++)
        {
            if (_popProgress[i] < 0.35) continue;
            var cx = Canvas.GetLeft(_items[i]) + ItemWidth / 2;
            var cy = Canvas.GetTop(_items[i]) + ItemHeight / 2;
            var dx = pt.X - cx;
            var dy = pt.Y - cy;
            var rot = _itemRotation[i];
            var cos = Math.Cos(rot);
            var sin = Math.Sin(rot);
            var lx = dx * cos + dy * sin;
            var ly = -dx * sin + dy * cos;
            var nx = lx / (ItemWidth / 2 + 8);
            var ny = ly / (ItemHeight / 2 + 8);
            var score = nx * nx + ny * ny;
            if (score <= 1 && score < bestScore)
            {
                bestScore = score;
                best = i;
            }
        }
        return best;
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
    // 因此额外用系统光标位置定时刷新悬停项，保证 tips 和翻页实时生效。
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
                    UpdateHover(new Point(-9999, -9999));
                    return;
                }

                UpdateHover(pt);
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
