using AirPodsPlugin.Core;
using AirPodsPlugin.Views;
using yopet.Sdk;

namespace AirPodsPlugin;

public sealed partial class AirPodsPlugin : PluginBase
{
    // ── 弹窗（UI 线程） ──

    private void ApplyToUi(AirPodsViewState view, bool trigger)
    {
        var host = _host;
        if (host is null)
            return;

        try
        {
            LogStateOnce(view);

            var title = ResolveTitle(view.BluetoothAddress, view.ModelName);

            if (trigger || _card is null)
            {
                ShowCard(host, view, title, TimeSpan.FromSeconds(DurationSeconds));
                return;
            }

            if (!_popupLive)
                return;

            // 弹窗还开着：原地刷新电量并把停留时间顺延；
            // 已经看到合盖广播的话不用等满配置的停留时间，很快收起
            var stillShowing = _card.IsAttached;
            if (!stillShowing && (DateTime.UtcNow - _shownAt).TotalSeconds > 2)
            {
                // 用户手动关掉了或者已经自动收起：这一轮不再打扰
                _popupLive = false;
                _connectWait = null;
                _disconnectWait = null;
                return;
            }

            var duration = IsLidClosed(view) ? LidCloseDismissDelay : TimeSpan.FromSeconds(DurationSeconds);
            if (_clickDismissAt is { } clickDismissAt)
            {
                // 单击打开的页面：广播只刷新数据，不把自动收起的时间往后拖
                var remaining = clickDismissAt - DateTime.UtcNow;
                if (remaining < TimeSpan.FromMilliseconds(200))
                    return;
                duration = remaining;
            }

            _card.Update(view);
            host.ShowBubbleContent(_card.Root, BubbleTitle(title), duration, prioritize: true);
        }
        catch (Exception ex)
        {
            Logger.Warn($"显示 AirPods 弹窗失败：{ex.Message}");
        }
    }

    /// <summary>这条广播表示「盖已合上」（两只耳机都在仓里、盖子关着）。</summary>
    private static bool IsLidClosed(AirPodsViewState view) =>
        view.HasCase && view.BothInCase && !view.LidOpened;

    private void ShowCard(IPluginHost host, AirPodsViewState state, string title, TimeSpan duration)
    {
        var card = new AirPodsBubbleCard(state);
        _card = card;
        _cardAddress = state.BluetoothAddress;
        _popupLive = true;
        _shownAt = DateTime.UtcNow;
        _clickDismissAt = null;
        _lastLoggedSummary = "";

        var address = state.BluetoothAddress;
        card.ConnectRequested += () => _ = RequestConnectAsync(card, address);
        card.DisconnectRequested += () => _ = RequestDisconnectAsync(card, address);

        host.ShowBubbleContent(card.Root, BubbleTitle(title), duration, prioritize: true);
        Logger.Info(address == PreviewAddress
            ? $"开盖弹窗：{Describe(state)}（预览）"
            : $"开盖弹窗：{Describe(state)}（设备 {address:X12}）");

        BindCardConnectState(card, address);
    }

    // ── 单击宠物：已连接时弹 AirPods 页面 ──

    /// <summary>
    /// 认领型处理器（UI 线程，由事件池在宠物单击时调用）。
    /// 已连接 → 接管并弹出 AirPods 页面（返回 true，其它插件的单击气泡这次不触发）；
    /// 没连接 → 不认领（返回 false），单击照常。
    /// </summary>
    private bool ClaimPetClick()
    {
        if (!IsEnabled || !IsClickPageEnabled)
            return false;

        if (_tracker is null || !_tracker.TryGetConnected(out var address))
            return false;

        // 没有可显示的数据（没收到过广播、也查不到配对型号）就先不认领，让单击照常触发其它插件
        if (LastViewOf(address) is null && BuildPlaceholderView(address) is null)
            return false;

        Post(() => ShowClickPage(address));
        return true;
    }

    /// <summary>单击打开的 AirPods 页面：自动收起（按「收起等待时间」），期间的广播只刷新数据、不延长。</summary>
    private void ShowClickPage(ulong address)
    {
        var host = _host;
        if (host is null)
            return;

        try
        {
            var state = LastViewOf(address) ?? BuildPlaceholderView(address);
            if (state is null)
                return;

            var title = ResolveTitle(address, state.ModelName);
            var duration = TimeSpan.FromSeconds(DurationSeconds);
            var dismissAt = DateTime.UtcNow + duration;

            if (_card is { } existing && _cardAddress == address && existing.IsAttached)
            {
                // 页面已经开着（比如开盖弹窗正显示着）：刷新一下，改成按时自动收起
                existing.Update(state);
                _clickDismissAt = dismissAt;
                host.ShowBubbleContent(existing.Root, BubbleTitle(title), duration, prioritize: true);
                return;
            }

            var card = new AirPodsBubbleCard(state);
            _card = card;
            _cardAddress = address;
            _popupLive = true;
            _shownAt = DateTime.UtcNow;
            _clickDismissAt = dismissAt;
            _lastLoggedSummary = "";
            BindCardConnectState(card, address);

            host.ShowBubbleContent(card.Root, BubbleTitle(title), duration, prioritize: true);
            Logger.Info($"单击宠物：弹出 AirPods 页面（设备 {address:X12}）");
        }
        catch (Exception ex)
        {
            Logger.Warn($"显示 AirPods 页面失败：{ex.Message}");
        }
    }

    /// <summary>这副耳机最近一次广播的状态（没有返回 null）。</summary>
    private AirPodsViewState? LastViewOf(ulong address)
    {
        lock (_stateLock)
            return _lastViews.TryGetValue(address, out var view) ? view : null;
    }

    /// <summary>连上了但还没收到过它的广播（比如开机时就连着、一直没开盖）：做一个电量未知的占位状态。</summary>
    private static AirPodsViewState? BuildPlaceholderView(ulong address)
    {
        foreach (var (modelId, pairedAddress) in BluetoothAudio.FindPairedAirPods())
        {
            if (pairedAddress != address)
                continue;

            return new AirPodsViewState
            {
                ModelId = modelId,
                ModelName = AirPodsProtocol.ModelNameOf(modelId),
                HasCase = AirPodsProtocol.HasCaseFor(modelId),
                BothInCase = false,
                LidOpened = false,
                BluetoothAddress = address,
            };
        }

        return null;
    }

    private void LogStateOnce(AirPodsViewState view)
    {
        var summary = Describe(view);
        if (summary == _lastLoggedSummary)
            return;

        _lastLoggedSummary = summary;
        Logger.Info($"状态：{summary}");
    }

    private static string Describe(AirPodsViewState s)
    {
        var mode = !s.HasCase ? "头戴" : s.BothInCaseState ? "仓内/旋转" : "取出/排列";
        return $"{s.ModelName} [{mode}] 左 {Format(s.LeftBattery)}{(s.LeftCharging ? "⚡" : "")} " +
               $"右 {Format(s.RightBattery)}{(s.RightCharging ? "⚡" : "")} " +
               $"仓 {Format(s.CaseBattery)}{(s.CaseCharging ? "⚡" : "")}";
    }

    private static string Format(int? percent) => percent is { } value ? $"{value}%" : "--";

    private static string BubbleTitle(string name) => $"🎧 {name}";

    private string ResolveTitle(ulong address, string modelName)
    {
        var configured = ConfiguredName;
        if (configured.Length > 0)
            return configured;

        lock (_namesLock)
        {
            // 先按广播地址精确匹配：家里有两副耳机时也能各自显示自己的名字
            if (address != 0 && _pairedNamesByAddress.TryGetValue(address, out var exact))
            {
                var stripped = StripFindMy(exact);
                if (stripped.Length > 0)
                    return stripped;
            }

            foreach (var name in _pairedNames)
            {
                if (name.EndsWith(FindMySuffix, StringComparison.OrdinalIgnoreCase))
                {
                    var stripped = StripFindMy(name);
                    if (stripped.Length > 0)
                        return stripped;
                }
            }

            foreach (var name in _pairedNames)
            {
                if (name.Contains("AirPods", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Beats", StringComparison.OrdinalIgnoreCase))
                    return name.Trim();
            }
        }

        return modelName;
    }

    private static string StripFindMy(string name)
    {
        var trimmed = name.Trim();
        return trimmed.EndsWith(FindMySuffix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^FindMySuffix.Length].Trim()
            : trimmed;
    }
}
