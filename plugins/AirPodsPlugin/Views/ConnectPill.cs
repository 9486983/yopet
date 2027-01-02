using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;

namespace AirPodsPlugin.Views;

/// <summary>
/// 卡片底部通栏的「连接 / 断开连接」胶囊按钮（196 宽、36 高、全圆角），图标 + 文字居中。
/// 颜色和内容都跟着状态走：
/// - 未连接：主题强调色实心胶囊，强调色的字（主操作，最显眼）；
/// - 已连接：中性浅底 + 细描边胶囊（次要操作，不抢眼）；
/// - 连接中 / 断开中：转圈 + 文案，整体变淡、不可点；
/// - 连接失败：警告色浅底胶囊，可点重试；
/// - 找不到已配对设备：整个隐藏。
/// 悬停略亮、按下轻微缩小，给一点可点的反馈。
/// </summary>
internal sealed class ConnectPill
{
    private readonly Border _pill;
    private readonly LucideIcon _icon;
    private readonly LucideIcon _spinner;
    private readonly TextBlock _label;
    private readonly RotateTransform _spinnerRotate = new();
    private readonly ScaleTransform _scale = new(1, 1);

    private bool _spinning;
    private long _spinLastTicks;
    private bool _busy;
    private bool _enabled;
    private bool _hover;
    private bool _pressed;
    private double _baseOpacity = 1;

    public Control Root => _pill;

    public event Action? Click;

    public ConnectPill()
    {
        _icon = new LucideIcon
        {
            Kind = LucideIconKind.Bluetooth,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _spinner = new LucideIcon
        {
            Kind = LucideIconKind.LoaderCircle,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            RenderTransform = _spinnerRotate,
            RenderTransformOrigin = RelativePoint.Center,
        };

        _label = new TextBlock
        {
            Text = "连接",
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _pill = new Border
        {
            Height = 36,
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            RenderTransform = _scale,
            RenderTransformOrigin = RelativePoint.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _icon, _spinner, _label },
            },
        };

        _pill.PointerEntered += (_, _) =>
        {
            _hover = true;
            UpdateFeedback();
        };
        _pill.PointerExited += (_, _) =>
        {
            _hover = false;
            UpdateFeedback();
        };
        _pill.PointerPressed += (_, e) =>
        {
            if (!_enabled)
                return;
            _pressed = true;
            UpdateFeedback();
            e.Pointer.Capture(_pill);
        };
        _pill.PointerReleased += (_, e) =>
        {
            if (!_pressed)
                return;
            _pressed = false;
            UpdateFeedback();
            e.Pointer.Capture(null);
            if (_enabled && _pill.IsPointerOver)
                Click?.Invoke();
        };
        _pill.PointerCaptureLost += (_, _) =>
        {
            _pressed = false;
            UpdateFeedback();
        };
        // 状态可能在卡片还没挂进窗口时就被设成「连接中」（比如预览动作里先建卡片再设状态）：
        // 挂上窗口时补启动转圈；摘下来就停，别让循环空跑。
        _pill.AttachedToVisualTree += (_, _) =>
        {
            if (_busy && !_spinning)
                StartSpinner(true);
        };
        _pill.DetachedFromVisualTree += (_, _) => _spinning = false;
    }

    /// <summary>按状态刷新按钮的配色、图标和文案（只能在 UI 线程调用）。</summary>
    public void SetState(ConnectButtonState state)
    {
        var visible = state != ConnectButtonState.Unavailable;
        _pill.IsVisible = visible;
        if (!visible)
            return;

        _enabled = state is ConnectButtonState.Idle or ConnectButtonState.Connected or ConnectButtonState.Failed;
        _pill.Cursor = _enabled ? new Cursor(StandardCursorType.Hand) : Cursor.Default;

        var busy = state is ConnectButtonState.Connecting or ConnectButtonState.Disconnecting;
        _busy = busy;
        _icon.IsVisible = !busy;
        _spinner.IsVisible = busy;
        StartSpinner(busy);

        var accent = state is ConnectButtonState.Idle or ConnectButtonState.Connecting;
        var danger = state == ConnectButtonState.Failed;

        var background = accent
            ? ArcDesignTokenKind.Accent
            : danger ? ArcDesignTokenKind.DangerSubtle : ArcDesignTokenKind.SurfaceMuted;
        var border = accent
            ? ArcDesignTokenKind.Accent
            : danger ? ArcDesignTokenKind.Danger : ArcDesignTokenKind.Border;
        var foreground = accent
            ? ArcDesignTokenKind.AccentForeground
            : danger ? ArcDesignTokenKind.Danger : ArcDesignTokenKind.Foreground;

        ArcTokens.Bind(_pill, Border.BackgroundProperty, background);
        ArcTokens.Bind(_pill, Border.BorderBrushProperty, border);
        ArcTokens.Bind(_icon, ArcGlyph.ForegroundProperty, foreground);
        ArcTokens.Bind(_spinner, ArcGlyph.ForegroundProperty, foreground);
        ArcTokens.Bind(_label, TextBlock.ForegroundProperty, foreground);

        _baseOpacity = busy ? 0.6 : 1;
        _hover = false;
        _pressed = false;
        UpdateFeedback();

        _icon.Kind = state switch
        {
            ConnectButtonState.Connected => LucideIconKind.BluetoothConnected,
            ConnectButtonState.Failed => LucideIconKind.BluetoothOff,
            _ => LucideIconKind.Bluetooth,
        };
        _label.Text = state switch
        {
            ConnectButtonState.Connecting => "连接中…",
            ConnectButtonState.Disconnecting => "断开中…",
            ConnectButtonState.Connected => "断开连接",
            ConnectButtonState.Failed => "重试连接",
            _ => "连接",
        };
    }

    private void UpdateFeedback()
    {
        _pill.Opacity = _baseOpacity * (_pressed ? 0.82 : _hover ? 0.92 : 1);
        var scale = _pressed ? 0.97 : 1;
        _scale.ScaleX = scale;
        _scale.ScaleY = scale;
    }

    /// <summary>
    /// 转圈动画：跟着渲染帧走（和 <see cref="AirPodsModelCard"/> 的旋转动画同一套路），
    /// 按经过的时间累加角度，0.8 秒一圈。
    /// </summary>
    private void StartSpinner(bool on)
    {
        if (on)
        {
            if (_spinning)
                return;

            // 还没挂进窗口就先不启动，等 AttachedToVisualTree 时补上
            if (TopLevel.GetTopLevel(_pill) is not { } top)
                return;

            _spinning = true;
            _spinLastTicks = 0;
            top.RequestAnimationFrame(OnSpinFrame);
        }
        else
        {
            if (!_spinning)
                return;

            _spinning = false;
            _spinnerRotate.Angle = 0;
        }
    }

    private void RequestSpinFrame()
    {
        if (TopLevel.GetTopLevel(_pill) is { } top)
            top.RequestAnimationFrame(OnSpinFrame);
    }

    private void OnSpinFrame(TimeSpan timestamp)
    {
        if (!_spinning)
            return;

        if (TopLevel.GetTopLevel(_pill) is null)
        {
            _spinning = false;
            return;
        }

        if (_spinLastTicks != 0)
        {
            var dt = (timestamp.Ticks - _spinLastTicks) / (double)TimeSpan.TicksPerSecond;
            if (dt > 0.25) dt = 0.25;   // 掉帧 / 休眠回来时别一下跳太快
            if (dt > 0)
                _spinnerRotate.Angle = (_spinnerRotate.Angle + dt * 360 / 0.8) % 360;
        }

        _spinLastTicks = timestamp.Ticks;
        RequestSpinFrame();
    }
}
