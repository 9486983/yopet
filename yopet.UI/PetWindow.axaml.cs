using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using yopet.UI.Animation;
using yopet.UI.Components;
using yopet.ViewModels;
using yopet.Views;

namespace yopet;

/// <summary>
/// 桌面宠物主窗口 —— 只负责 XAML 控件装配与事件转发：
///   - 气泡尾巴/偏移等控件层细节；
///   - 指针按下/拖拽/单击/双击的事件绑定（拖拽逻辑见 <see cref="PetDragController"/>）；
///   - 右键菜单（内容装配见 <see cref="PetContextMenu"/>）；
///   - 文件拖放（处理流程见 <see cref="PetFileDropHandler"/>）；
///   - 进度环动画（见 <see cref="OrbitRingAnimation"/>）；
///   - 通用弹窗外壳（见 <see cref="DialogWindowFactory"/>）。
/// </summary>
public partial class PetWindow : Window
{
    private PetViewModel? _vm;
    private DateTime _lastClick = DateTime.MinValue;
    private int _clickToken; // 用于作废过期的单击延迟检查
    private Window? _actionsWindow;

    private bool _petHovered;
    private bool _bubbleHovered;
    private bool _bubbleDismissPending;
    private CancellationTokenSource? _bubbleDismissCts;
    private CancellationTokenSource? _hoverReleaseCts;
    private readonly BubbleAnimator _bubbleAnimator;

    private readonly PetDragController _drag;
    private readonly OrbitRingAnimation _ring;
    private readonly PetFileDropHandler _fileDrop;

    public PetWindow()
    {
        InitializeComponent();

        _drag = new PetDragController(this, () => _vm);
        _ring = new OrbitRingAnimation(OrbitStarHost, OrbitTrack, OrbitStarGlint);
        _fileDrop = new PetFileDropHandler(this, PetBody, () => _vm);
        _bubbleAnimator = new BubbleAnimator(
            BubbleRoot, BubblePopup, () => _vm?.IsBubbleContentActive == true);

        BubbleBody?.SizeChanged += (_, _) => UpdateBubbleTail();
        BubblePopup.Opened += (_, _) =>
        {
            UpdateBubbleTail();
            NonActivatingWindow.Apply(BubblePopup.Child);
        };
        BubblePopup.Closed += (_, _) =>
        {
            // Popup 关闭时可能收不到 PointerExited，避免悬停状态残留导致以后气泡无法自动收起
            _bubbleHovered = false;
            _bubbleDismissPending = false;
            _bubbleAnimator.OnPopupClosed();
            UpdateHoverHold();
        };
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        t.Tick += (_, _) =>
        {
            if (IsVisible) Topmost = true;
            // 游戏退出全屏后，把被压住的气泡补上
            if (_vm is { } vm && (vm.IsReacting || vm.IsShowingThought || vm.IsBubbleContentActive))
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

    private const double BubbleTextMaxWidth = 220;
    private static readonly Thickness BubbleTextPadding = new(14, 8);
    private static readonly Thickness BubbleContentPadding = new(12, 10);

    private Action? _bubbleContentInterrupted;

    /// <summary>
    /// 在宠物气泡里展示任意自定义控件（审批卡片、额度摘要等）—— 气泡除了文本也能容纳插件内容。
    /// 这是该能力的唯一 UI 层实现：插件通过 SDK 的 <c>IPluginHost.ShowBubbleContent</c> 调用，
    /// 宿主桥接（PluginHostUiBridge）负责 UI 线程、自动关闭与弹窗互斥后转到这里。
    /// 气泡保持原来的宽度（220），内容自行适配；<paramref name="title"/> 不为空时复用气泡原生标题行显示
    /// （使用独立的 BubbleContentTitle，不会被并发的思考气泡标题覆盖）；
    /// <paramref name="onInterrupted"/> 在新内容顶替本内容时调用（用于取消旧弹窗，避免结果悬挂）。
    /// 返回的 Action 用于清空内容并恢复文本气泡样式。必须在 UI 线程调用。
    /// </summary>
    public Action ShowBubbleContent(
        Control content,
        string? title = null,
        Action? onInterrupted = null,
        TimeSpan? duration = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (duration is { } wait && wait <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration), "duration 必须大于 0");

        // 同一份内容刷新（例如悬浮期间周期刷新）：只更新标题/延长展示时间，不重播动画
        if (_vm is { IsBubbleContentActive: true } && ReferenceEquals(BubbleContentHost.Content, content))
        {
            CancelBubbleDismissTimer();
            UpdateBubbleContentTitle(title);
            if (duration is { } extend) ScheduleBubbleDismiss(content, extend);
            return () => RequestClearBubbleContent(content);
        }

        CancelBubbleDismissTimer();

        // 与文本气泡共用同一套退场/入场动画：旧内容先上移淡出，再切换自定义内容并淡入
        _bubbleAnimator.SwapCustom(() =>
        {
            if (BubbleContentHost.Content is Control previous && !ReferenceEquals(previous, content))
            {
                var interrupted = _bubbleContentInterrupted;
                _bubbleContentInterrupted = null;
                interrupted?.Invoke();
            }

            _bubbleContentInterrupted = onInterrupted;
            _bubbleDismissPending = false;
            BubbleContentHost.Content = content;
            BubbleSurface.Padding = BubbleContentPadding;
            // 文本气泡按内容自适应宽度；自定义内容必须占满原气泡宽度（220），否则会被内容尺寸撑窄
            BubbleSurface.Width = BubbleTextMaxWidth;
            if (_vm is { } vm)
            {
                vm.BubbleContentTitle = string.IsNullOrWhiteSpace(title) ? "" : PetViewModel.FormatBubbleTitle(title);
                vm.IsBubbleContentTitled = !string.IsNullOrWhiteSpace(title);
                vm.IsBubbleContentActive = true;
                // 自定义内容接管后再取消文本状态，避免中间出现 IsAnyBubbleVisible=false 导致弹窗先关闭
                vm.DismissThoughtForCustomContent();
            }
            UpdateBubbleTail();

            if (duration is { } lifetime)
                ScheduleBubbleDismiss(content, lifetime);
        });

        return () => RequestClearBubbleContent(content);
    }

    private void UpdateBubbleContentTitle(string? title)
    {
        if (_vm is not { } vm) return;
        vm.BubbleContentTitle = string.IsNullOrWhiteSpace(title) ? "" : PetViewModel.FormatBubbleTitle(title);
        vm.IsBubbleContentTitled = !string.IsNullOrWhiteSpace(title);
    }

    private void ScheduleBubbleDismiss(Control content, TimeSpan duration)
    {
        var cts = new CancellationTokenSource();
        _bubbleDismissCts = cts;
        _ = Task.Delay(duration, cts.Token).ContinueWith(task =>
        {
            if (task.IsCanceled) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested || !ReferenceEquals(BubbleContentHost.Content, content)) return;
                if (IsBubbleHovered)
                {
                    // 鼠标悬停在宠物或气泡上时先不收起，等移开后再关闭
                    _bubbleDismissPending = true;
                    return;
                }
                RequestClearBubbleContent(content);
            });
        }, TaskScheduler.Default);
    }

    private void CancelBubbleDismissTimer()
    {
        var previous = _bubbleDismissCts;
        _bubbleDismissCts = null;
        _bubbleDismissPending = false;
        if (previous == null) return;
        previous.Cancel();
        previous.Dispose();
    }

    private bool IsBubbleHovered => _petHovered || _bubbleHovered;

    private void UpdateHoverHold()
    {
        var hovered = IsBubbleHovered;
        _vm?.SetBubbleHovered(hovered);

        var release = _hoverReleaseCts;
        _hoverReleaseCts = null;
        if (release != null)
        {
            release.Cancel();
            release.Dispose();
        }

        if (hovered || !_bubbleDismissPending) return;

        // 鼠标从宠物移到气泡（两个窗口）时留一点缓冲，避免刚离开宠物就把已经到期的气泡关掉
        var cts = new CancellationTokenSource();
        _hoverReleaseCts = cts;
        _ = Task.Delay(250, cts.Token).ContinueWith(task =>
        {
            if (task.IsCanceled) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested || IsBubbleHovered || !_bubbleDismissPending) return;
                _bubbleDismissPending = false;
                if (BubbleContentHost.Content is Control content)
                    RequestClearBubbleContent(content);
            });
        }, TaskScheduler.Default);
    }

    /// <summary>插队通知：立即收起当前非交互自定义气泡，让后续优先消息尽快显示。</summary>
    public bool InterruptBubbleContentForPriority()
    {
        if (BubbleContentHost.Content is not Control content) return false;
        if (_bubbleContentInterrupted != null) return false; // 审批等交互气泡不打断
        RequestClearBubbleContent(content);
        return true;
    }

    private void OnBubbleCloseClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (BubbleContentHost.Content is Control content)
        {
            var interrupted = _bubbleContentInterrupted;
            if (interrupted != null)
            {
                // 交互气泡：交给插件/宿主的取消流程，由其 close 回调收起气泡
                _bubbleContentInterrupted = null;
                interrupted();
                return;
            }
            RequestClearBubbleContent(content);
            return;
        }

        _vm?.CloseThought();
    }

    /// <summary>请求收起自定义内容：先播退场动画，再真正清空气泡里的内容。</summary>
    private void RequestClearBubbleContent(Control content)
    {
        if (!ReferenceEquals(BubbleContentHost.Content, content)) return;
        CancelBubbleDismissTimer();
        _bubbleAnimator.HideCustom(() => ClearBubbleContent(content));
    }

    private void ClearBubbleContent(Control content)
    {
        if (!ReferenceEquals(BubbleContentHost.Content, content)) return;

        CancelBubbleDismissTimer();
        _bubbleContentInterrupted = null;
        BubbleContentHost.Content = null;
        BubbleSurface.Padding = BubbleTextPadding;
        BubbleSurface.Width = double.NaN;
        BubbleSurface.MaxWidth = BubbleTextMaxWidth;
        if (_vm is { } vm)
        {
            vm.IsBubbleContentActive = false;
            vm.IsBubbleContentTitled = false;
            vm.BubbleContentTitle = "";
        }
        UpdateBubbleTail();
    }

    private void OnBubblePointerEntered(object? sender, PointerEventArgs e)
    {
        _bubbleHovered = true;
        UpdateHoverHold();
    }

    private void OnBubblePointerExited(object? sender, PointerEventArgs e)
    {
        _bubbleHovered = false;
        UpdateHoverHold();
    }

    /// <summary>气泡定位目标（供弹窗 Popup 定位用）</summary>
    public Control BubbleTarget => PetBody;

    public Control? BubbleBody => BubbleSurface;

    /// <summary>当前自定义气泡内容（无则为 null）。</summary>
    public Control? CurrentBubbleContent => BubbleContentHost.Content as Control;

    public bool BubbleIsOpen => BubblePopup.IsOpen;

    /// <summary>在独立透明窗口中显示内容，避免 Popup 内无法创建 Arc 覆盖层。</summary>
    public Window ShowDialog(Control content) =>
        DialogWindowFactory.ShowOn(this, content);

    /// <summary>
    /// 在宠物旁边打开一个页面窗口（尺寸测量、定位与关闭按钮见 <see cref="DialogWindowFactory"/>）。
    /// </summary>
    public static Window ShowDialogOn(
        Window owner,
        Control content,
        bool showClose = true,
        Func<double>? bottomInset = null) =>
        DialogWindowFactory.ShowOn(owner, content, showClose, bottomInset);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as PetViewModel;
        if (_vm == null) return;

        _vm.BubbleSwapScheduler = _bubbleAnimator.Swap;
        _vm.BubbleHideScheduler = _bubbleAnimator.Hide;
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

    // ── 进度环动画（倾斜的五角星沿椭圆轨道公转，详见 OrbitRingAnimation） ──
    private void StartRingAnimation() => _ring.Start();
    private void StopRingAnimation() => _ring.Stop();

    private void OnCancelTaskPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
        _vm?.CancelRunningTaskCommand.Execute(null);
    }

    // ── 手动拖拽（状态机见 PetDragController） ──
    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e) => _drag.OnPointerPressed(e);
    private void OnWindowPointerMoved(object? sender, PointerEventArgs e) => _drag.OnPointerMoved(e);
    private void OnWindowPointerReleased(object? sender, PointerReleasedEventArgs e) => _drag.OnPointerReleased(e);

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
        _drag.ResetMoved();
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
                if (token != _clickToken || _drag.DragMoved) return;
                _vm?.OnPetClicked(); // 通知插件（事件池）
                _vm?.SingleClickCommand.Execute(null);
            });
        }
    }

    // ── 悬浮提示（事件绑定与转发，业务由事件池协调） ──
    private void OnPetPointerEntered(object? sender, PointerEventArgs e)
    {
        _petHovered = true;
        UpdateHoverHold();
        _vm?.OnPetHoverEntered();
    }

    private void OnPetPointerExited(object? sender, PointerEventArgs e)
    {
        _petHovered = false;
        UpdateHoverHold();
        _vm?.OnPetHoverExited();
    }

    // ── 右键菜单（内容装配见 PetContextMenu） ──
    private void OnPetContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        ShowPetActions();
        e.Handled = true;
    }

    private void ShowPetActions()
    {
        if (_vm == null || _actionsWindow?.IsVisible == true) return;

        var window = PetContextMenu.Show(this, _vm, Close);
        _actionsWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_actionsWindow, window))
                _actionsWindow = null;
        };
    }

    // ── 文件拖放（处理流程见 PetFileDropHandler） ──
    private void OnDragEnter(object? sender, DragEventArgs e) => _fileDrop.OnDragEnter(e);
    private void OnDragOver(object? sender, DragEventArgs e) => _fileDrop.OnDragOver(e);
    private void OnDragLeave(object? sender, DragEventArgs e) => _fileDrop.OnDragLeave(e);

    private async void OnDrop(object? sender, DragEventArgs e) => await _fileDrop.OnDropAsync(e);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        var pos = Position;
        _vm?.SavePosition(pos.X, pos.Y);
        _vm?.Cleanup();
        _bubbleAnimator.Dispose();
        base.OnClosing(e);
    }
}
