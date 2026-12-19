using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Runtime.CompilerServices;
using TKCode.Arc.Icons.Lucide;
using TKCode.Arc.Motion;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.ViewModels;
using yopet.UI.Animation;
using yopet.UI.Components;
using yopet.Views;

namespace yopet;

public partial class PetWindow : Window
{
    private PetViewModel? _vm;
    private DateTime _lastClick = DateTime.MinValue;
    private bool _isDragging;
    private bool _dragMoved; // 本次按下期间是否发生了拖拽位移
    private int _clickToken; // 用于作废过期的单击延迟检查
    private const double DragThreshold = 4; // 拖拽判定阈值（屏幕像素）
    private PixelPoint _dragStartWinPos; // 按下时的窗口 Position
    private PixelPoint _dragStartScreenMouse; // 按下时鼠标屏幕坐标
    private int _lastScreenX; // 上一帧鼠标屏幕 X 坐标
    private Window? _actionsWindow;

    public PetWindow()
    {
        InitializeComponent();
        BubbleBody?.SizeChanged += (_, _) => UpdateBubbleTail();
        BubblePopup.Opened += (_, _) =>
        {
            UpdateBubbleTail();
            MakeNonActivating(BubblePopup.Child);
        };
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        t.Tick += (_, _) =>
        {
            if (IsVisible) Topmost = true;
            // 游戏退出全屏后，把被压住的气泡补上
            if (_vm is { } vm && (vm.IsReacting || vm.IsShowingThought))
                vm.RefreshBubbleVisibility();
        };
        t.Start();
    }

    /// <summary>气泡较窄时改用居中直尾巴，避免尾巴落在圆角上产生缺口。</summary>
    private void UpdateBubbleTail()
    {
        var width = BubbleBody?.Bounds.Width ?? 0;
        var useStraight = width > 0 && width < 92;
        CurvedTail.IsVisible = !useStraight;
        StraightTail.IsVisible = useStraight;
    }

    private static string T(string key) => Localization.T(key);

    // ── 让气泡窗口永不抢焦点（无边框全屏游戏下也不会被踢出全屏） ──
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static void MakeNonActivating(Control? visual)
    {
        if (!OperatingSystem.IsWindows() || visual is null) return;

        try
        {
            var handle = (TopLevel.GetTopLevel(visual))?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) return;

            var ex = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
            var target = ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            if (target != ex) SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(target));
        }
        catch
        {
            // 拿不到句柄就算了，别因为这个小功能把气泡弄挂
        }
    }

    /// <summary>气泡定位目标（供弹窗 Popup 定位用）</summary>
    public Control BubbleTarget => PetBody;

    public Control? BubbleBody =>
        BubblePopup.Child is Grid grid && grid.Children.Count > 0
            ? grid.Children[0] as Control
            : null;

    public bool BubbleIsOpen => BubblePopup.IsOpen;

    /// <summary>在独立透明窗口中显示内容，避免 Popup 内无法创建 Arc 覆盖层。</summary>
    public Window ShowDialog(Control content) =>
        CreateDialogWindow(this, content);

    /// <summary>
    /// 在宠物旁边打开一个页面窗口。
    /// 默认把窗口底部对齐到气泡底部（没有气泡时对齐到宠物头顶），
    /// 这样所有页面看上去都是从同一个位置「长」出来的。
    /// </summary>
    public static Window ShowDialogOn(
        Window owner,
        Control content,
        bool showClose = true,
        Func<double>? bottomInset = null) =>
        CreateDialogWindow(owner, content, showClose, bottomInset);

    private static Window CreateDialogWindow(
        Window owner,
        Control content,
        bool showClose = true,
        Func<double>? bottomInset = null)
    {
        var screen = owner.Screens.ScreenFromWindow(owner);
        var workArea = screen?.WorkingArea;
        var scaling = screen?.Scaling ?? 1.0;
        var maxWidth = (workArea is { } areaW ? areaW.Width - 16 : 1200) / scaling;
        var maxHeight = (workArea is { } areaH ? areaH.Height - 16 : 900) / scaling;
        double width;
        if (!double.IsNaN(content.Width))
        {
            width = Math.Min(content.Width, maxWidth);
        }
        else
        {
            // 内容没写死宽度（页面型弹窗）：按它自己的期望宽度开窗，
            // 否则固定 420 会把「卡片写了 MinWidth」的页面从两侧裁掉
            content.Measure(new Size(maxWidth, maxHeight));
            var desiredWidth = content.DesiredSize.Width;

            // 未挂载的控件量出来可能接近 0（没有主题/模板时），低于下限就按默认宽度开窗，
            // 否则会出现「窗口只有 100 多像素、内容两侧全被裁」的情况
            width = double.IsNaN(desiredWidth) || desiredWidth < yopet.UI.Theme.YopetLayout.DialogMinWidth
                ? yopet.UI.Theme.YopetLayout.DialogWidth
                : Math.Min(desiredWidth, maxWidth);
        }
        var chromeInset = DialogChrome.GetInset(content);
        var showHostDragBar = DialogChrome.GetHostDragBar(content);
        var buttonInset = DialogChrome.GetButtonInset(content);

        // 窗口尺寸会被工作区（距离按当前屏幕 DPI 换算成 DIP）钳制；
        // 内容如果写了比窗口更大的固定宽高，先把内容本身也收到窗口尺寸内，否则会被壳层裁掉。
        if (!double.IsNaN(content.Width) && content.Width > width) content.Width = width;
        if (!double.IsNaN(content.Height) && content.Height > maxHeight) content.Height = maxHeight;

        content.Measure(new Size(width, maxHeight));
        var measuredHeight = content.DesiredSize.Height;
        var estimatedHeight = double.IsNaN(content.Height)
            ? Math.Min(Math.Max(measuredHeight, 160), maxHeight)
            : Math.Min(content.Height, maxHeight);

        var window = new Window
        {
            Width = width,
            MaxWidth = maxWidth,
            MaxHeight = maxHeight,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowDecorations = WindowDecorations.None,
            CanResize = false,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
        };

        var shell = new Grid { Width = width };
        shell.Children.Add(content);

        TKCode.Arc.Button? closeButton = null;

        if (showClose)
        {
            if (showHostDragBar)
            {
                var dragBar = new Border
                {
                    Height = 34,
                    Background = Brushes.Transparent,
                    Cursor = new Cursor(StandardCursorType.SizeAll),
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
                    Margin = new Thickness(chromeInset, chromeInset, chromeInset, 0),
                };
                dragBar.PointerPressed += (_, e) =>
                {
                    if (!e.GetCurrentPoint(dragBar).Properties.IsLeftButtonPressed) return;
                    window.BeginMoveDrag(e);
                    e.Handled = true;
                };
                dragBar.ZIndex = 90;
                shell.Children.Add(dragBar);
            }

            var closeIcon = new LucideIcon
            {
                Kind = LucideIconKind.X,
                Size = 16,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            TKCode.Arc.ArcTokens.Bind(closeIcon, TKCode.Arc.ArcGlyph.ForegroundProperty,
                TKCode.Arc.DesignTokens.ArcDesignTokenKind.Foreground);

            var close = YopetActions.Ghost("");
            close.Content = closeIcon;
            close.Width = 32;
            close.Height = 32;
            close.MinWidth = 0;
            close.MinHeight = 0;
            close.CornerRadius = new CornerRadius(16);   // 32×32 → 正圆悬浮背景
            close.Padding = new Thickness(0);
            close.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            close.VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center;
            close.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
            close.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            close.Margin = new Thickness(0, DialogChrome.GetCloseTop(content) + chromeInset, buttonInset + chromeInset, 0);
            close.Click += (_, _) => window.Close();
            close.ZIndex = 100;
            shell.Children.Add(close);
            closeButton = close;
        }

        window.Content = shell;

        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                window.Close();
        };

        void Fit()
        {
            if (workArea is not { } bounds) return;
            var actualWidth = (int)Math.Ceiling((window.Bounds.Width <= 1 ? width : window.Bounds.Width) * scaling);
            var actualHeight = (int)Math.Ceiling((window.Bounds.Height <= 1 ? estimatedHeight : window.Bounds.Height) * scaling);
            var x = owner.Position.X + (int)(owner.Bounds.Width * scaling / 2 - actualWidth / 2.0);
            var y = owner.Position.Y - (int)Math.Clamp(actualHeight + 24, 180, bounds.Height - 40);

            // 所有页面统一：底部对齐气泡底部（没有气泡时对齐宠物头顶）
            if (owner is PetWindow pet)
            {
                try
                {
                    // Align with the flat bottom of the bubble body, not the tail tip.
                    var body = pet.BubbleBody;
                    var bubbleBottom = pet.BubbleIsOpen && body is { Bounds.Height: > 0 }
                        ? body.PointToScreen(new Point(0, body.Bounds.Height)).Y
                        : pet.BubbleTarget.PointToScreen(new Point(0, 0)).Y - 26;
                    var inset = (int)Math.Ceiling(bottomInset?.Invoke() ?? 0);
                    y = (int)Math.Ceiling((double)bubbleBottom) - actualHeight + inset;
                }
                catch
                {
                    // The pet visual is not attached during early startup.
                }
            }

            x = Math.Clamp(x, bounds.X + 8, bounds.Right - actualWidth - 8);
            y = Math.Clamp(y, bounds.Y + 8, bounds.Bottom - actualHeight - 8);
            window.Position = new PixelPoint(x, y);
        }

        MotionKit.PrepareReveal(content);
        window.Opened += (_, _) =>
        {
            // 内容挂上去之后才知道它想让关闭按钮对齐到哪一行
            if (closeButton is not null)
            {
                closeButton.Margin = new Thickness(
                    0, DialogChrome.GetCloseTop(content) + chromeInset, buttonInset + chromeInset, 0);
            }

            MotionKit.PlayReveal(content);
            Dispatcher.UIThread.Post(Fit, DispatcherPriority.Loaded);
        };
        window.SizeChanged += (_, _) => Fit();
        Fit();

        window.Show();
        return window;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as PetViewModel;
        if (_vm == null) return;

        SyncFrameDuration(_vm.AnimFrameDurationMs);
        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PetViewModel.AnimFrameDurationMs))
                SyncFrameDuration(_vm.AnimFrameDurationMs);
            else if (args.PropertyName == nameof(PetViewModel.SpritesheetPath))
                UpdateBubbleOffset();
            else if (args.PropertyName == nameof(PetViewModel.IsTaskRunning))
            {
                if (_vm.IsTaskRunning) StartRingAnimation();
                else StopRingAnimation();
            }
        };
        Dispatcher.UIThread.Post(() => AdjustSize());
        Dispatcher.UIThread.Post(() => UpdateBubbleOffset(), DispatcherPriority.Loaded);
    }

    private void SyncFrameDuration(double ms) => PetSprite.FrameDurationMs = (int)Math.Round(ms);
    private void AdjustSize() { Width = 120; Height = 120; }

    private void UpdateBubbleOffset()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var t = PetSprite.ContentTopY;
            if (t < 0) { BubblePopup.VerticalOffset = -8; return; }
            BubblePopup.VerticalOffset = Math.Min(-8 + t * (80.0 / PetSprite.FrameHeight), 0);
        }, DispatcherPriority.Loaded);
    }

    // ── 进度环动画：倾斜的五角星沿椭圆轨道公转（行星式近大远小） ──
    // Arc 的 MotionTimeline 线性时钟由共享帧批逐帧上报；属于「功能上报」而非装饰，Reduced 动效等级下照常运行。
    private MotionTimeline? _orbitTimeline;
    private static readonly TimeSpan OrbitPeriod = TimeSpan.FromMilliseconds(1400);

    // 轨道投影：水平半径拉开、垂直半径压扁 = 轨道平面倾斜；深度由 sin 相位给出，越近越大越实、越远越小越淡
    private const double OrbitRadiusX = 9;
    private const double OrbitRadiusY = 2.4;
    private const double OrbitNearScale = 1.1;
    private const double OrbitFarScale = 0.62;
    private const double OrbitNearOpacity = 1.0;
    private const double OrbitFarOpacity = 0.35;

    // 轨道平面整体再斜 -14°：椭圆长轴斜过来，更像从侧上方看到的行星轨道（与轨道椭圆的 RotateTransform 同角）
    private const double OrbitPlaneDegrees = -14;
    private static readonly double OrbitPlaneRad = OrbitPlaneDegrees * Math.PI / 180;
    private static readonly double OrbitPlaneCos = Math.Cos(OrbitPlaneRad);
    private static readonly double OrbitPlaneSin = Math.Sin(OrbitPlaneRad);

    // 星星自转：每次启动时在区间内随机一个角速度（度/秒），慢悠悠地转，不会快到晃眼
    private const double OrbitSpinMinDegreesPerSecond = 80;
    private const double OrbitSpinMaxDegreesPerSecond = 180;
    private double _orbitSpinDegreesPerOrbit;
    private double _orbitSpinAngle;
    private double _lastOrbitPhase;

    // 最近点（phase 0.25）和最远点（phase 0.75）都高亮闪一下：整颗星叠白色脉冲。
    // 最远点本来压到 OrbitFarOpacity（0.35），先临时把星星透明度抬回来，闪起来才看得见。
    private const double OrbitNearPhase = 0.25;
    private const double OrbitFarPhase = 0.75;
    private const double OrbitGlintWindow = 0.085;   // 高亮衰减窗口（公转相位），约 0.24 秒
    private const double OrbitGlintMaxOpacity = 0.8; // 峰值时白色叠加层的透明度：星星明显提亮但仍是星形
    private const double OrbitFarFlashBoost = 0.55;  // 最远点闪烁时额外抬高的透明度（叠加在 0.35 上）

    // 变换对象一次创建、逐帧复用：每帧只写几个数值，不新建对象、不触发布局
    // 星星保持正着自转（不做平面压扁 / 倾斜，保证星形始终清晰）
    private readonly RotateTransform _orbitSpin = new();
    private readonly RotateTransform _orbitTrackTilt = new(OrbitPlaneDegrees);
    private readonly ScaleTransform _orbitScale = new(1, 1);
    private readonly TranslateTransform _orbitMove = new();
    private TransformGroup? _orbitTransform;

    private void StartRingAnimation()
    {
        StopRingAnimation();
        // 自转速率随机：度/秒 → 每次公转（OrbitPeriod）转过的角度
        var spinDegreesPerSecond = OrbitSpinMinDegreesPerSecond
            + Random.Shared.NextDouble() * (OrbitSpinMaxDegreesPerSecond - OrbitSpinMinDegreesPerSecond);
        _orbitSpinDegreesPerOrbit = spinDegreesPerSecond * OrbitPeriod.TotalSeconds;
        _orbitSpinAngle = 0;
        _lastOrbitPhase = 0;
        _orbitSpin.Angle = 0;

        // 轴心显式设为相对中心（XAML 里 0.5,0.5 会被当成绝对坐标）
        var center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        OrbitStarHost.RenderTransformOrigin = center;
        OrbitTrack.RenderTransformOrigin = center;
        OrbitTrack.RenderTransform = _orbitTrackTilt;
        // 变换顺序（从先到后）：自转 → 近大远小 → 位移（星星不倾斜）
        _orbitTransform ??= new TransformGroup
        {
            Children = new Transforms { _orbitSpin, _orbitScale, _orbitMove },
        };
        OrbitStarHost.RenderTransform = _orbitTransform;
        _orbitTimeline = MotionKit.StartClock(OrbitStarHost, OrbitPeriod, StepOrbit);
    }

    /// <summary>
    /// 公转一帧：phase 0..1 → 椭圆轨道位置（整体倾斜 OrbitPlaneDegrees） + 近大远小（深度 = sin 相位）
    /// + 自转（按推进的公转相位换算时间增量累加角度）+ 最近 / 最远点高亮。
    /// </summary>
    private void StepOrbit(double phase)
    {
        var angle = phase * 2 * Math.PI;
        var depth = Math.Sin(angle);          // -1 = 最远，+1 = 最近
        var near = (depth + 1) * 0.5;         // 0..1

        var localX = OrbitRadiusX * Math.Cos(angle);
        var localY = OrbitRadiusY * depth;    // 近处偏下、远处偏上，形成俯视倾斜轨道的错觉
        _orbitMove.X = localX * OrbitPlaneCos - localY * OrbitPlaneSin;
        _orbitMove.Y = localX * OrbitPlaneSin + localY * OrbitPlaneCos;
        var scale = OrbitFarScale + (OrbitNearScale - OrbitFarScale) * near;
        _orbitScale.ScaleX = scale;
        _orbitScale.ScaleY = scale;

        // 自转：公转一圈 phase 从 1 回到 0，这里按相位差换算出本帧推进的时间比例
        var phaseDelta = phase - _lastOrbitPhase;
        if (phaseDelta < 0) phaseDelta += 1;
        _lastOrbitPhase = phase;
        _orbitSpinAngle += phaseDelta * _orbitSpinDegreesPerOrbit;
        _orbitSpin.Angle = _orbitSpinAngle % 360;

        // 最近 / 最远点高亮：smoothstep 淡入淡出，整颗星星提亮一下。
        // 最远点基础透明度很低（0.35），闪烁时把它抬起来，否则白色叠加层也跟着变淡看不见。
        var nearPulse = GlintPulse(phase, OrbitNearPhase);
        var farPulse = GlintPulse(phase, OrbitFarPhase);
        var baseOpacity = OrbitFarOpacity + (OrbitNearOpacity - OrbitFarOpacity) * near;
        OrbitStarHost.Opacity = Math.Min(1.0, baseOpacity + farPulse * OrbitFarFlashBoost);
        OrbitStarGlint.Opacity = Math.Max(nearPulse, farPulse) * OrbitGlintMaxOpacity;
    }

    /// <summary>相位脉冲：离 center 越近越亮（0..1，smoothstep），窗口外为 0；相位是环形的。</summary>
    private static double GlintPulse(double phase, double center)
    {
        var distance = Math.Abs(phase - center);
        if (distance > 0.5) distance = 1 - distance;
        if (distance >= OrbitGlintWindow) return 0;
        var t = 1 - distance / OrbitGlintWindow;
        return t * t * (3 - 2 * t);
    }

    private void StopRingAnimation()
    {
        if (_orbitTimeline == null) return;
        _orbitTimeline.Dispose();
        _orbitTimeline = null;
        _orbitMove.X = 0;
        _orbitMove.Y = 0;
        _orbitSpin.Angle = 0;
        OrbitStarHost.Opacity = 1;
        OrbitStarGlint.Opacity = 0;
    }

    private void OnCancelTaskPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
        _vm?.CancelRunningTaskCommand.Execute(null);
    }

    // ── 手动拖拽（计算方向 + 更新位置） ──
    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        try
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _isDragging = true;
            _dragMoved = false;
            _dragStartWinPos = Position;
            _dragStartScreenMouse = this.PointToScreen(e.GetCurrentPoint(this).Position);
            _lastScreenX = _dragStartScreenMouse.X;
            e.Pointer.Capture(this);
        }
        catch
        {
            // 弹窗/切换时控件可能短暂脱离视觉树，PointToScreen 会抛异常
            _isDragging = false;
        }
    }

    private void OnWindowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging || _vm == null) return;

        var curPt = e.GetCurrentPoint(this);
        if (!curPt.Properties.IsLeftButtonPressed)
        {
            EndDrag();
            return;
        }

        // 窗口位置 = 起始窗口位置 + (当前鼠标屏幕坐标 - 起始鼠标屏幕坐标)
        var curScreen = this.PointToScreen(curPt.Position);
        if (Math.Abs(curScreen.X - _dragStartScreenMouse.X) > DragThreshold ||
            Math.Abs(curScreen.Y - _dragStartScreenMouse.Y) > DragThreshold)
        {
            _dragMoved = true;
        }
        Position = new PixelPoint(
            _dragStartWinPos.X + (curScreen.X - _dragStartScreenMouse.X),
            _dragStartWinPos.Y + (curScreen.Y - _dragStartScreenMouse.Y));

        // 根据鼠标屏幕坐标增量判断方向
        var dScreenX = curScreen.X - _lastScreenX;
        _lastScreenX = curScreen.X;
        if (Math.Abs(dScreenX) > 1)
            _vm.AnimCurrentRow = dScreenX > 0 ? 1 : 2;
    }

    private void OnWindowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging) return;

        // 兜底：即使没有收到 PointerMoved，松手位置明显偏离也视为拖拽
        try
        {
            var cur = this.PointToScreen(e.GetCurrentPoint(this).Position);
            if (Math.Abs(cur.X - _dragStartScreenMouse.X) > DragThreshold ||
                Math.Abs(cur.Y - _dragStartScreenMouse.Y) > DragThreshold)
            {
                _dragMoved = true;
            }
        }
        catch { }

        EndDrag();
    }

    private void EndDrag()
    {
        _isDragging = false;
        _lastScreenX = 0;
        _vm?.ScheduleIdleAfterDrag();
    }

    // ── 单击 / 双击 ──
    private void OnPetPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        try
        {
            var properties = e.GetCurrentPoint(this).Properties;
            if (properties.IsRightButtonPressed)
            {
                ShowPetActions();
                e.Handled = true;
                return;
            }
            if (!properties.IsLeftButtonPressed) return;
        }
        catch { return; }
        _dragMoved = false;
        var now = DateTime.Now;
        if ((now - _lastClick).TotalMilliseconds < 350)
        {
            _lastClick = DateTime.MinValue;
            _clickToken++; // 作废上一次按下排队的单击检查
            _vm?.OnPetDoubleClicked(); // 通知插件（事件池）
        }
        else
        {
            _lastClick = now;
            var token = ++_clickToken;
            Dispatcher.UIThread.Post(async () =>
            {
                await Task.Delay(400);
                // 令牌已变化（发生了双击）或期间发生过拖拽 → 不视为单击
                if (token != _clickToken || _dragMoved) return;
                _vm?.OnPetClicked(); // 通知插件（事件池）
                _vm?.SingleClickCommand.Execute(null);
            });
        }
    }

    // ── 悬浮提示（事件绑定与转发，业务由事件池协调） ──
    private void OnPetPointerEntered(object? sender, PointerEventArgs e)
        => _vm?.OnPetHoverEntered();

    private void OnPetPointerExited(object? sender, PointerEventArgs e)
        => _vm?.OnPetHoverExited();

    // ── 右键菜单 ──
    private void OnPetContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        ShowPetActions();
        e.Handled = true;
    }

    private void ShowPetActions()
    {
        if (_vm == null || _actionsWindow?.IsVisible == true) return;

        var panel = new StackPanel { Spacing = 0, Width = 196 };
        Window? actionWindow = null;

        void AddRow(
            string header,
            Action invoke,
            bool danger = false,
            LucideIconKind? icon = null)
        {
            var button = danger
                ? YopetActions.Danger(header, icon)
                : YopetActions.Ghost(header, icon);
            button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            button.MinHeight = 28;
            TKCode.Arc.ArcTokens.Bind(button, TemplatedControl.FontSizeProperty,
                TKCode.Arc.DesignTokens.ArcDesignTokenKind.TypeSM);
            button.Padding = new Thickness(7, 0);
            button.Click += (_, _) =>
            {
                actionWindow?.Close();
                invoke();
            };
            panel.Children.Add(button);
        }

        static string ActionText(PetActionConfig action) => string.Join(
            " ",
            new[]
            {
                action.Name,
                action.Group,
                action.Display?.Name?.Invoke(),
                action.Display?.Group?.Invoke(),
            }.Where(text => !string.IsNullOrWhiteSpace(text)));

        static bool IsTodoText(string text) =>
            text.Contains("待办", StringComparison.Ordinal)
            || text.Contains("Todo", StringComparison.OrdinalIgnoreCase);

        static bool IsTodoAction(PetActionConfig action) => IsTodoText(ActionText(action));

        static bool IsPinnedText(string text) =>
            text.Contains("Pinned", StringComparison.OrdinalIgnoreCase)
            || text.Contains("PinTop", StringComparison.OrdinalIgnoreCase)
            || text.Contains("置顶", StringComparison.Ordinal)
            || text.Contains("窗口", StringComparison.Ordinal);

        static bool IsPinnedAction(PetActionConfig action) => IsPinnedText(ActionText(action));

        void AddHeading(string text, LucideIconKind? icon = null)
        {
            var heading = new TextBlock
            {
                Text = YopetIcons.DisplayText(text),
                TextWrapping = TextWrapping.Wrap,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                Opacity = 0.72,
                IsHitTestVisible = false,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            TKCode.Arc.ArcTokens.Bind(heading, TextBlock.ForegroundProperty,
                TKCode.Arc.DesignTokens.ArcDesignTokenKind.TextMuted);
            TKCode.Arc.ArcTokens.Bind(heading, TextBlock.FontSizeProperty,
                TKCode.Arc.DesignTokens.ArcDesignTokenKind.TypeXS);

            var row = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 5,
                Margin = new Thickness(8, 7, 8, 3),
                IsHitTestVisible = false,
            };

            if (icon is { } kind)
            {
                var iconView = new LucideIcon
                {
                    Kind = kind,
                    Size = 11,
                    Opacity = 0.72,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                };
                TKCode.Arc.ArcTokens.Bind(iconView, TKCode.Arc.ArcGlyph.ForegroundProperty,
                    TKCode.Arc.DesignTokens.ArcDesignTokenKind.TextMuted);
                row.Children.Add(iconView);
            }

            row.Children.Add(heading);
            panel.Children.Add(row);
        }

        void AddSeparator()
        {
            var line = new Border { Height = 1, Margin = new Thickness(5, 3) };
            TKCode.Arc.ArcTokens.Bind(line, Border.BackgroundProperty,
                TKCode.Arc.DesignTokens.ArcDesignTokenKind.BorderSubtle);
            panel.Children.Add(line);
        }

        if (_vm.IsSessionActive)
        {
            var session = _vm.CurrentSession;
            var title = session?.Title ?? T("Localization.PetWindow.Session");
            var status = session?.Status ?? "";
            var statusSuffix = string.IsNullOrEmpty(status) ? "" : $"（{status}）";
            AddRow(string.Format(
                    T("Localization.PetWindow.MenuEndSession"), title, statusSuffix),
                () => _vm.EndSessionCallback?.Invoke(),
                icon: LucideIconKind.CircleStop);
            AddSeparator();
        }
        else if (_vm.IsActivated)
        {
            var name = _vm.ActivatedFileAction?.Name ?? "";
            AddRow(string.Format(
                    T("Localization.PetWindow.MenuUnlock"), name),
                () => _vm.DeactivateAction(),
                icon: LucideIconKind.LockOpen);
            AddSeparator();
        }

        AddRow(T("Localization.PetWindow.MenuPetdex"), OpenPetdex,
            icon: LucideIconKind.BookOpen);
        AddRow(T("Localization.PetWindow.ReloadPlugins"),
            () => _vm?.ReloadPluginsCallback?.Invoke(),
            icon: LucideIconKind.RefreshCw);
        AddSeparator();

        _vm.RefreshActionsCallback?.Invoke();
        if (_vm.Actions.Count > 0)
        {
            var groups = _vm.Actions
                .GroupBy(a => string.IsNullOrEmpty(a.Display?.Group?.Invoke() ?? a.Group)
                    ? ""
                    : (a.Display?.Group?.Invoke() ?? a.Group))
                .Select(group => new
                {
                    Key = group.Key,
                    Actions = group.ToList(),
                })
                .ToList();

            // 整个待办分组（待办清单 + 导入邮件）移动到窗口置顶分组之后
            var todoGroup = groups.FirstOrDefault(group =>
                IsTodoText(group.Key) || group.Actions.Any(IsTodoAction));
            var pinnedGroup = groups.FirstOrDefault(group =>
                IsPinnedText(group.Key) || group.Actions.Any(IsPinnedAction));

            if (todoGroup is not null
                && pinnedGroup is not null
                && !ReferenceEquals(todoGroup, pinnedGroup))
            {
                groups.Remove(todoGroup);
                var index = groups.IndexOf(pinnedGroup);
                if (index >= 0) groups.Insert(index + 1, todoGroup);
            }

            foreach (var group in groups)
            {
                if (!string.IsNullOrEmpty(group.Key) && group.Actions.Count > 1)
                    AddHeading(group.Key, LucideIconKind.Puzzle);

                foreach (var action in group.Actions)
                {
                    var name = YopetIcons.DisplayText(
                        action.Display?.Name?.Invoke() ?? action.Name);
                    AddRow(name,
                        () => _vm?.PerformActionCommand.Execute(action),
                        icon: YopetIcons.Resolve(action.Emoji, LucideIconKind.Puzzle));
                }
            }
            AddSeparator();
        }

        AddRow(T("Localization.PetWindow.MenuClose"), Close,
            danger: true, icon: LucideIconKind.Power);

        var surface = new YopetSurface
        {
            Width = 212,
            Padding = new Thickness(5, 3, 2, 3),
            Child = new ScrollViewer
            {
                Content = panel,
                MaxHeight = Math.Min(440, (Screens.ScreenFromWindow(this)?.WorkingArea.Height ?? 800) - 48),
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            },
        };

        actionWindow = CreateDialogWindow(this, surface, showClose: false);
        actionWindow.Deactivated += (_, _) => actionWindow.Close();
        actionWindow.Closed += (_, _) =>
        {
            if (ReferenceEquals(_actionsWindow, actionWindow))
                _actionsWindow = null;
        };
        _actionsWindow = actionWindow;
    }

    private async void OpenPetdex()
    {
        if (_vm == null) return;
        _vm.ReloadPetdexPets();
        var pets = _vm.PetdexPets;

        // 确保缩略图已生成
        foreach (var pet in pets)
            ThumbnailCache.EnsureThumbnail(pet);

        var items = pets.Select(p => new Dictionary<string, string>
        {
            ["id"] = p.Id,
            ["name"] = p.Name,
            ["thumb_path"] = ThumbnailCache.GetThumbPath(p.Id),
        }).ToList();

        var config = new ListDialogConfig
        {
            LayoutMode = ListDialogLayoutMode.CardGrid,
            Width = 300,
            Title = T("Localization.Petdex.Title"),
            Emoji = "🎮",
            CardTextKey = "name",
            CardFallbackEmoji = "🎮",
            CardImageProvider = row => row.GetValueOrDefault("thumb_path"),
            Items = items,
        };

        config.ToolbarActions.Add(new ListToolbarAction
        {
            Emoji = "⏬",
            Label = T("Localization.Petdex.Install"),
            IsPrimary = true,
            Callback = async () =>
            {
                var petName = await InputDialog.ShowAsync(this,
                    T("Localization.Petdex.InstallPetTitle"),
                    T("Localization.Petdex.InstallPetPlaceholder"));
                if (string.IsNullOrEmpty(petName)) return;
                await InstallPet(petName, config);
            },
        });

        try
        {
            var selected = await ListDialog.ShowAsync(this, config);
            if (selected != null && selected.TryGetValue("id", out var petId))
            {
                // 确保弹窗完全关闭后再切换宠物
                await Task.Delay(50);
                _vm.ApplyPetById(petId);
                _vm.ShowReaction("✨");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Petdex] {ex}");
        }
    }

    private async Task InstallPet(string petName, ListDialogConfig config)
    {
        var output = new System.Text.StringBuilder();

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c npx --yes petdex install {petName}",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var proc = new System.Diagnostics.Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) output.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) output.AppendLine(e.Data); };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        _vm?.ShowFileDropInfo(T("Localization.PetWindow.InstallingTitle"),
            string.Format(T("Localization.PetWindow.Installing"), petName));

        var exitTask = proc.WaitForExitAsync();
        var completed = await Task.WhenAny(exitTask, Task.Delay(120_000));
        if (completed != exitTask)
        {
            proc.Kill();
            _vm?.ShowFileDropInfo(T("Localization.PetWindow.TimeoutTitle"),
                string.Format(T("Localization.PetWindow.InstallTimeout"), petName));
            return;
        }

        if (proc.ExitCode == 0)
        {
            _vm?.ShowFileDropInfo(T("Localization.PetWindow.InstalledTitle"),
                string.Format(T("Localization.PetWindow.Installed"), petName));
            _vm?.ReloadPetdexPets();
            config.NotifyDataChanged();
        }
        else
        {
            var err = output.ToString().Trim();
            if (err.Length > 100) err = err[..100] + "...";
            _vm?.ShowFileDropInfo(T("Localization.PetWindow.InstallFailedTitle"), err);
        }
    }

    // ── 文件拖放 ──
    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy;
        if (_vm == null) return;
        if (_vm.IsActivated) return;
        if (_vm.FileActions.Count == 0) return;

        var (exts, tp) = TryGetDropInfo(e);
        var actions = _vm.FileActions.Where(a => a.Matches(exts, tp)).ToList();
        if (actions.Count == 0) return;
        var b = PetBody.Bounds;
        var pt = this.PointToScreen(new Point(b.X + b.Width / 2, b.Y + b.Height / 2));
        Views.FileRadialMenu.ShowDuringDrag(this, actions, pt, act => _vm.ActivateAction(act));
    }

    private static (HashSet<string>, ItemType) TryGetDropInfo(DragEventArgs e)
    {
        try
        {
            var items = e.DataTransfer?.TryGetFiles();
            if (items == null || !items.Any()) return ([], ItemType.Both);
            var isDir = items[0] is IStorageFolder;
            var exts = new HashSet<string>();
            foreach (var item in items)
            {
                var ext = Path.GetExtension(item.Path.LocalPath)?.ToLowerInvariant();
                if (!string.IsNullOrEmpty(ext)) exts.Add(ext);
            }
            return (exts, isDir ? ItemType.Folder : ItemType.File);
        }
        catch { return ([], ItemType.Both); }
    }

    private static string[] ReadFilesSync(DragEventArgs e)
    {
        try
        {
            var items = e.DataTransfer?.TryGetFiles();
            if (items != null) return items.Select(i => i.Path.LocalPath).ToArray();
        }
        catch { }
        return [];
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        _vm?.ShowReaction("\U0001f44b");
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_vm == null) return;

        var files = ReadFilesSync(e);
        if (files.Length == 0) return;

        // 先交给插件文件管线（Chain of Responsibility）；没人认领再回退到原来的激活动作
        var (_, itemType) = TryGetDropInfo(e);
        try
        {
            if (await _vm.TryHandleDropAsync(files, itemType)) return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[FilePipeline] {ex}");
        }

        if (!_vm.IsActivated || _vm.ActivatedFileAction?.ActionCallback == null) return;
        _vm.ShowReaction("\U0001f4cc");
        // 插件回调有独立异常边界：插件炸了不能把宠物一起带走
        yopet.UI.PluginCallbacks.Fire(() => _vm.ActivatedFileAction.ActionCallback(files),
            _vm.ActivatedFileAction.Name);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        var pos = Position;
        _vm?.SavePosition(pos.X, pos.Y);
        _vm?.Cleanup();
        base.OnClosing(e);
    }
}
