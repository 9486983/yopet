using AirPodsPlugin.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;

namespace AirPodsPlugin.Views;

/// <summary>「连接 / 断开」按钮的显示状态。</summary>
internal enum ConnectButtonState
{
    /// <summary>没连着电脑：显示「连接」，可点。</summary>
    Idle,
    /// <summary>正在连：显示「连接中…」+ 加载中，不可点。</summary>
    Connecting,
    /// <summary>已连着电脑：显示「断开连接」，可点。</summary>
    Connected,
    /// <summary>正在断：显示「断开中…」+ 加载中，不可点。</summary>
    Disconnecting,
    /// <summary>连接失败：显示「连接失败，重试」，可点。</summary>
    Failed,
    /// <summary>没找到对应的已配对蓝牙设备：不显示按钮。</summary>
    Unavailable,
}

/// <summary>
/// 打开耳机仓时在宠物气泡里弹出的电量卡。按型号选内容：
/// - 有 3D 旋转素材的型号（AirPods 第 1/2/3 代）→ <see cref="AirPodsModelCard"/>（旋转动画 / 取下耳机后的静态排列）；
/// - 其它型号 → <see cref="AirPodsVectorCard"/>（矢量画的耳机与充电仓）。
/// 卡片下方是「连接 / 断开连接」按钮：把这副耳机连到电脑上或断开（和 Windows 设置里那两个按钮同一机制）。
/// 只创建一次，同一轮开盖期间收到的新广播只调用 <see cref="Update"/> 原地刷新。
/// </summary>
internal sealed class AirPodsBubbleCard
{
    private readonly StackPanel _root;
    private readonly AirPodsModelCard? _modelCard;
    private readonly AirPodsVectorCard? _vectorCard;
    private readonly TKCode.Arc.Button _connectButton;
    private readonly LucideIcon _connectIcon;
    private readonly TextBlock _connectText;

    public Control Root => _root;

    /// <summary>卡片此刻是否还挂在气泡里（用户点了关闭 / 自动收起后变为 false）。</summary>
    public bool IsAttached { get; private set; }

    /// <summary>按钮当前所处的状态。</summary>
    public ConnectButtonState ConnectState { get; private set; } = ConnectButtonState.Idle;

    /// <summary>用户点了「连接」（或在连接失败后点了重试）。</summary>
    public event Action? ConnectRequested;

    /// <summary>用户点了「断开连接」。</summary>
    public event Action? DisconnectRequested;

    public AirPodsBubbleCard(AirPodsViewState initial)
    {
        Control content;
        var assets = AirPodsModelAssets.ForModel(initial.ModelId);
        if (assets is not null)
        {
            _modelCard = new AirPodsModelCard(assets);
            content = _modelCard.Root;
            _modelCard.Update(initial);
        }
        else
        {
            _vectorCard = new AirPodsVectorCard(initial);
            content = _vectorCard.Root;
        }

        _connectIcon = new LucideIcon
        {
            Kind = LucideIconKind.Bluetooth,
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(_connectIcon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.Foreground);

        _connectText = new TextBlock
        {
            Text = "连接",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(_connectText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        _connectButton = new TKCode.Arc.Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _connectIcon, _connectText },
            },
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            MinWidth = 88,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        };
        _connectButton.Click += (_, _) => OnConnectButtonClick();

        _root = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _root.Children.Add(content);
        _root.Children.Add(_connectButton);

        _root.AttachedToVisualTree += (_, _) => IsAttached = true;
        _root.DetachedFromVisualTree += (_, _) => IsAttached = false;
    }

    public void Update(AirPodsViewState state)
    {
        _modelCard?.Update(state);
        _vectorCard?.Update(state);
    }

    /// <summary>更新「连接 / 断开」按钮的显示状态（只能在 UI 线程调用）。</summary>
    public void SetConnectState(ConnectButtonState state)
    {
        ConnectState = state;
        _connectButton.IsVisible = state != ConnectButtonState.Unavailable;
        _connectButton.IsEnabled = state is ConnectButtonState.Idle or ConnectButtonState.Connected or ConnectButtonState.Failed;
        _connectIcon.Kind = state switch
        {
            ConnectButtonState.Connected => LucideIconKind.BluetoothConnected,
            ConnectButtonState.Connecting => LucideIconKind.BluetoothSearching,
            ConnectButtonState.Failed => LucideIconKind.BluetoothOff,
            _ => LucideIconKind.Bluetooth,
        };
        _connectText.Text = state switch
        {
            ConnectButtonState.Connecting => "连接中…",
            ConnectButtonState.Disconnecting => "断开中…",
            ConnectButtonState.Connected => "断开连接",
            ConnectButtonState.Failed => "连接失败，重试",
            _ => "连接",
        };
    }

    private void OnConnectButtonClick()
    {
        switch (ConnectState)
        {
            case ConnectButtonState.Connected:
                DisconnectRequested?.Invoke();
                break;
            case ConnectButtonState.Idle:
            case ConnectButtonState.Failed:
                ConnectRequested?.Invoke();
                break;
        }
    }
}
