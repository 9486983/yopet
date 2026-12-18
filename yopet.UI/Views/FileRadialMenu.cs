using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using yopet.Core.Models;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>
/// 文件拖放时弹出的扇形菜单：选项以水平胶囊沿圆弧排开，从第 1 项开始依次弹出。
/// 贴近屏幕边缘/角落时自动换边并把整条扇形平移到屏幕内；选项较多时分页展示，把文件拖到收起的一端会自动翻页。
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
    private readonly List<double> _curWidth = [];      // 胶囊当前宽度（悬停拉宽/收起动画中的即时值）
    private readonly List<double> _expandedWidth = []; // 悬停时展开到的宽度
    private readonly List<double> _widthFrom = [];
    private readonly List<double> _widthTo = [];
    private readonly List<long> _widthAnimStart = [];
    private readonly List<int> _growDir = [];          // 拉宽方向：+1 向右（左缘不动），-1 向左（右缘不动）
    private readonly List<double> _itemX0 = [];        // 折叠态胶囊左缘（窗口坐标）
    private readonly List<double> _itemY0 = [];
    private double _allowMinX = double.NegativeInfinity; // 屏幕内可用区域（相对宠物中心的 DIP）
    private double _allowMaxX = double.PositiveInfinity;
    private readonly bool[] _itemReady;
    private readonly List<RotateTransform> _rotT = [];
    private readonly List<ScaleTransform> _scaleT = [];
    private readonly List<TranslateTransform> _moveT = [];
    private RadialMenuPageBadgeView? _prevBadge;
    private RadialMenuPageBadgeView? _nextBadge;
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
    private const double MaxExpandedWidth = 320; // 悬停拉宽上限（屏幕空间足够时）
    private const int WidthAnimMs = 170;         // 悬停拉宽 / 收起的动画时长
    private const int PageSize = 5;              // 每页最多展示的选项数
    private const double FanStepDeg = 22;        // 相邻选项的夹角
    private const double MinRadius = 120;
    private const double InwardPopDistance = 40; // 弹出时从宠物中心向外滑出的距离
    private const int ItemStaggerMs = 55;        // 从第 1 项开始的逐项延迟
    private const int ItemPopDurationMs = 280;
    private const int PageCollapseMs = 130;
    private const int PageSwitchCooldownMs = 240;
    private const double FloatAmplitude = 1.8;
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

        // 预建选项控件（先不定位）：先量出描述文字宽度，才能算出悬停拉宽后的窗口包围盒
        for (var i = 0; i < count; i++)
        {
            var action = actions[i];
            var slot = i % PageSize;
            var angle = SlotAngle(slot);

            var item = new RadialMenuItemView
            {
                Width = ItemWidth,
                Height = ItemHeight,
                CollapsedWidth = ItemWidth,
                Cursor = new Cursor(StandardCursorType.Hand),
                Opacity = 0,
                RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                ItemName = YopetIcons.DisplayText(action.Name),
                Detail = action.Description ?? "",
                Icon = YopetIcons.Create(action.Emoji, 15),
            };

            // 变换对象一次创建、逐帧复用：浮动/弹出动画每帧只改数值，不再新建对象制造 GC 压力
            var rotT = new RotateTransform();
            var scaleT = new ScaleTransform(1, 1);
            var moveT = new TranslateTransform();
            item.RenderTransform = new TransformGroup { Children = new Transforms { rotT, scaleT, moveT } };
            _rotT.Add(rotT);
            _scaleT.Add(scaleT);
            _moveT.Add(moveT);

            _items.Add(item);
            _itemAngle.Add(angle);
            _itemRotation.Add(SlotRotation(slot));
            _popProgress.Add(0);
            _floatOffset.Add(0);
            _hoverScale.Add(1);
            _curWidth.Add(ItemWidth);
            _expandedWidth.Add(ItemWidth);
            _widthFrom.Add(ItemWidth);
            _widthTo.Add(ItemWidth);
            _widthAnimStart.Add(long.MinValue);
            _growDir.Add(1);
            _itemX0.Add(0);
            _itemY0.Add(0);
        }

        _itemReady = new bool[_items.Count];

        // 悬停拉宽：按描述文字宽度 + 屏幕可用空间，逐项确定展开宽度与方向（贴边时只往屏幕内侧拉）
        ComputeExpansionWidths();

        // 计算窗口包围盒：以宠物中心为原点，覆盖所有槽位（含贴边时的整体平移与悬停展开态）、翻页圆点与说明卡
        const double WinPad = 22;
        var (fMinX, fMaxX, fMinY, fMaxY) = FanBounds(_baseAngle, _facing, slotCount, paged);
        fMinX += _offsetX; fMaxX += _offsetX; fMinY += _offsetY; fMaxY += _offsetY;
        var (eMinX, eMaxX, eMinY, eMaxY) = ExpandedBounds();
        if (eMinX <= eMaxX)
        {
            fMinX = Math.Min(fMinX, eMinX); fMaxX = Math.Max(fMaxX, eMaxX);
            fMinY = Math.Min(fMinY, eMinY); fMaxY = Math.Max(fMaxY, eMaxY);
        }
        var contentMinX = fMinX;
        var contentMaxX = fMaxX;
        var contentMinY = fMinY;
        var contentMaxY = fMaxY;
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

        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            var cx = _fanX + _radius * Math.Cos(_itemAngle[i]);
            var cy = _fanY + _radius * Math.Sin(_itemAngle[i]);
            _itemX0[i] = cx - ItemWidth / 2;
            _itemY0[i] = cy - ItemHeight / 2;
            item.DetailOnLeft = _growDir[i] < 0;
            Canvas.SetLeft(item, _itemX0[i]);
            Canvas.SetTop(item, _itemY0[i]);
            canvas.Children.Add(item);
        }

        for (var i = 0; i < _items.Count; i++) ApplyTransform(i);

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
        _allowMinX = double.NegativeInfinity;
        _allowMaxX = double.PositiveInfinity;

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

        // 屏幕内水平可用区域（相对宠物中心），悬停拉宽时用来限制展开宽度与方向
        _allowMinX = -spaceLeft;
        _allowMaxX = spaceRight;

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

    /// <summary>
    /// 悬停拉宽：按每项描述文字的实测宽度算出目标宽度，并夹在屏幕可用空间内；
    /// 贴边时优先朝屏幕内侧（空间更大的一侧）拉宽，对侧边缘保持不动。
    /// </summary>
    private void ComputeExpansionWidths()
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(_items[i].Detail)) continue;

            var fx = _offsetX + _radius * Math.Cos(_itemAngle[i]);
            var need = Math.Min(MaxExpandedWidth, ItemWidth + _items[i].MeasureDetailWidth());
            if (need <= ItemWidth + 1) continue;

            // 向左拉宽时右缘不动，向右拉宽时左缘不动
            var capRight = _allowMaxX - (fx - ItemWidth / 2);
            var capLeft = (fx + ItemWidth / 2) - _allowMinX;
            var dir = capRight >= capLeft ? 1 : -1;
            var cap = Math.Max(ItemWidth, dir > 0 ? capRight : capLeft);
            _growDir[i] = dir;
            _expandedWidth[i] = Math.Min(need, cap);
        }
    }

    /// <summary>所有选项在悬停展开态下的包围盒（相对宠物中心）；没有可展开项时返回空区间。</summary>
    private (double MinX, double MaxX, double MinY, double MaxY) ExpandedBounds()
    {
        double minX = double.MaxValue, maxX = double.MinValue;
        double minY = double.MaxValue, maxY = double.MinValue;
        for (var i = 0; i < _items.Count; i++)
        {
            if (_expandedWidth[i] <= ItemWidth) continue;
            var fx = _offsetX + _radius * Math.Cos(_itemAngle[i]);
            var fy = _offsetY + _radius * Math.Sin(_itemAngle[i]);
            var left = _growDir[i] > 0 ? fx - ItemWidth / 2 : fx + ItemWidth / 2 - _expandedWidth[i];
            minX = Math.Min(minX, left);
            maxX = Math.Max(maxX, left + _expandedWidth[i]);
            minY = Math.Min(minY, fy - ItemHeight / 2);
            maxY = Math.Max(maxY, fy + ItemHeight / 2);
        }
        return (minX, maxX, minY, maxY);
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

    private static RadialMenuPageBadgeView CreateBadge(Point pos, double arrowDeg)
    {
        var badge = new RadialMenuPageBadgeView
        {
            Width = BadgeSize,
            Height = BadgeSize,
            ArrowDegrees = arrowDeg,
            IsHitTestVisible = false,
            ZIndex = 15,
        };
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
        _prevBadge.SetVisual(hasPrev, _hoveredBadge == 1);
        _nextBadge.SetVisual(hasNext, _hoveredBadge == 2);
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
            SetItemExpanded(_hoveredIndex, false);
            ApplyTransform(_hoveredIndex);
        }
        _hoveredIndex = -1;
        _hoveredBadge = 0;

        var oldStart = _pageStart;
        var oldEnd = Math.Min(_actions.Count, _pageStart + PageSize);
        for (var i = oldStart; i < oldEnd; i++) ResetItemWidth(i);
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

    /// <summary>按当前弹出进度/浮动偏移/悬停缩放，更新某一项复用的渲染变换（不分配新对象）。</summary>
    private void ApplyTransform(int index)
    {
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

        var scaleT = _scaleT[index];
        if (Math.Abs(scaleT.ScaleX - scale) > 0.0001)
        {
            scaleT.ScaleX = scale;
            scaleT.ScaleY = scale;
        }
        var moveT = _moveT[index];
        moveT.X = popX;
        moveT.Y = popY;
        if (rot != 0) _rotT[index].Angle = rot * 180 / Math.PI;

        var opacity = Math.Min(1, t * 3);
        var item = _items[index];
        if (Math.Abs(item.Opacity - opacity) > 0.001) item.Opacity = opacity;
    }

    private void StartFloating()
    {
        _floatTimer?.Stop();
        // 16ms ≈ 60fps：拉宽动画与浮动/弹出都能逐帧推进（原先 30ms 只有约 33fps，观感明显发顿）
        _floatTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var startTime = DateTime.UtcNow;
        _floatTimer.Tick += (_, _) =>
        {
            if (_closed) return;
            StepWidths();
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
            SetItemExpanded(_hoveredIndex, false);
            ApplyTransform(_hoveredIndex);
        }

        if (idx >= 0 && idx < _items.Count)
        {
            _items[idx].IsHighlighted = true;
            _hoverScale[idx] = 1.06;
            SetItemExpanded(idx, true);
            ApplyTransform(idx);
        }
        _hoveredIndex = idx;
        StepWidths();
    }

    // ── 悬停拉宽：宽度动画与命中区 ──

    /// <summary>设置某项的宽度目标（展开为描述腾出空间，收起回到折叠宽度）。</summary>
    private void SetItemExpanded(int index, bool expanded)
    {
        if (index < 0 || index >= _items.Count) return;
        var target = expanded ? _expandedWidth[index] : ItemWidth;
        if (Math.Abs(_widthTo[index] - target) < 0.01) return;
        _widthFrom[index] = _curWidth[index];
        _widthTo[index] = target;
        _widthAnimStart[index] = Environment.TickCount64;
    }

    /// <summary>立即把某项复位成折叠宽度（翻页收起时用）。</summary>
    private void ResetItemWidth(int index)
    {
        _curWidth[index] = ItemWidth;
        _widthFrom[index] = ItemWidth;
        _widthTo[index] = ItemWidth;
        _widthAnimStart[index] = long.MinValue;
        ApplyItemWidth(index);
    }

    /// <summary>推进当前页正在进行的宽度动画（由浮动定时器每帧调用）。</summary>
    private void StepWidths()
    {
        var now = Environment.TickCount64;
        var start = _pageStart;
        var end = Math.Min(_actions.Count, start + PageSize);
        for (var i = start; i < end; i++)
        {
            if (_widthAnimStart[i] == long.MinValue) continue;
            var t = Math.Min(1, (now - _widthAnimStart[i]) / (double)WidthAnimMs);
            var w = _widthFrom[i] + (_widthTo[i] - _widthFrom[i]) * EaseOutCubic(t);
            if (t >= 1)
            {
                w = _widthTo[i];
                _widthAnimStart[i] = long.MinValue;
            }
            if (Math.Abs(w - _curWidth[i]) < 0.01) continue;
            _curWidth[i] = w;
            ApplyItemWidth(i);
        }
    }

    /// <summary>把当前宽度写回控件：朝屏幕内侧长出来的那一侧固定，另一侧边缘不动。</summary>
    private void ApplyItemWidth(int index)
    {
        var item = _items[index];
        var w = _curWidth[index];
        item.Width = w;
        Canvas.SetLeft(item, _growDir[index] < 0 ? _itemX0[index] + ItemWidth - w : _itemX0[index]);
        item.ShowDetail = w > ItemWidth + 0.5;
    }

    /// <summary>
    /// 把光标坐标反旋转到胶囊本地坐标做椭圆命中检测，只考虑当前页。
    /// 带有滞回：当前悬停项仍在命中区内时，只有光标明确进入其它选项的胶囊本体（不加外扩余量）才切换，
    /// 光标卡在两个胶囊之间的空隙时不会来回抢、宽度也不再来回伸缩。
    /// </summary>
    private int FindNearestIndex(Point pt)
    {
        var start = _pageStart;
        var end = Math.Min(_actions.Count, start + PageSize);

        // 注意：展开时胶囊中心会横向偏移（一侧边缘固定），顶/底项的光标常贴在竖直边缘，
        // 继续用椭圆判定会因横向偏移掉出命中区、刚展开又收起来回抖；这里改用带余量的矩形判定，
        // 原折叠位置始终落在矩形内，光标不动就能稳稳保持悬停。
        if (_hoveredIndex >= start && _hoveredIndex < end && _popProgress[_hoveredIndex] >= 0.35
            && HitTestRect(pt, _hoveredIndex, 10))
        {
            var bestOther = -1;
            var bestOtherScore = double.MaxValue;
            for (var i = start; i < end; i++)
            {
                if (i == _hoveredIndex || _popProgress[i] < 0.35) continue;
                var s = HitTest(pt, i, 0);
                if (s >= 0 && s < bestOtherScore)
                {
                    bestOtherScore = s;
                    bestOther = i;
                }
            }
            return bestOther >= 0 ? bestOther : _hoveredIndex;
        }

        var best = -1;
        var bestScore = double.MaxValue;
        for (var i = start; i < end; i++)
        {
            if (_popProgress[i] < 0.35) continue;
            var score = HitTest(pt, i, 8);
            if (score >= 0 && score < bestScore)
            {
                bestScore = score;
                best = i;
            }
        }
        return best;
    }

    /// <summary>当前悬停项的保持判定：胶囊当前矩形（含外扩 pad）内都算仍悬停。</summary>
    private bool HitTestRect(Point pt, int i, double pad)
    {
        var w = _curWidth[i];
        var left = Canvas.GetLeft(_items[i]);
        var top = Canvas.GetTop(_items[i]);
        return pt.X >= left - pad && pt.X <= left + w + pad
            && pt.Y >= top - pad && pt.Y <= top + ItemHeight + pad;
    }

    /// <summary>椭圆命中检测：命中返回归一化 score（≤1），未命中返回 -1；pad 为外扩命中余量。</summary>
    private double HitTest(Point pt, int i, double pad)
    {
        var w = _curWidth[i];
        var cx = Canvas.GetLeft(_items[i]) + w / 2;
        var cy = Canvas.GetTop(_items[i]) + ItemHeight / 2;
        var dx = pt.X - cx;
        var dy = pt.Y - cy;
        var rot = _itemRotation[i];
        var lx = dx;
        var ly = dy;
        if (rot != 0)
        {
            var cos = Math.Cos(rot);
            var sin = Math.Sin(rot);
            lx = dx * cos + dy * sin;
            ly = -dx * sin + dy * cos;
        }
        var nx = lx / (w / 2 + pad);
        var ny = ly / (ItemHeight / 2 + pad);
        var score = nx * nx + ny * ny;
        return score <= 1 ? score : -1;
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
