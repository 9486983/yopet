using AirPodsPlugin.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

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
    /// <summary>连接失败：显示「重试连接」，可点。</summary>
    Failed,
    /// <summary>没找到对应的已配对蓝牙设备：不显示按钮。</summary>
    Unavailable,
}

/// <summary>
/// 打开耳机仓时在宠物气泡里弹出的电量卡。按型号选内容：
/// - 有 3D 旋转素材的型号（AirPods 第 1/2/3 代）→ <see cref="AirPodsModelCard"/>（旋转动画 / 取下耳机后的静态排列）；
/// - 其它型号 → <see cref="AirPodsVectorCard"/>（矢量画的耳机与充电仓）。
/// 卡片下方是 <see cref="ConnectPill"/>：「连接 / 断开连接」胶囊按钮（和 Windows 设置里那两个按钮同一机制）。
/// 只创建一次，同一轮开盖期间收到的新广播只调用 <see cref="Update"/> 原地刷新。
/// </summary>
internal sealed class AirPodsBubbleCard
{
    private readonly StackPanel _root;
    private readonly AirPodsModelCard? _modelCard;
    private readonly AirPodsVectorCard? _vectorCard;
    private readonly ConnectPill _connectPill;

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

        _connectPill = new ConnectPill();
        _connectPill.Click += OnConnectButtonClick;
        _connectPill.Root.Margin = new Thickness(0, 10, 0, 0);
        _connectPill.SetState(ConnectState);

        _root = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _root.Children.Add(content);
        _root.Children.Add(_connectPill.Root);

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
        _connectPill.SetState(state);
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
