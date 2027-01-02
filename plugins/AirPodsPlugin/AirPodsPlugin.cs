using System.Globalization;
using AirPodsPlugin.Core;
using AirPodsPlugin.Views;
using yopet.Sdk;

namespace AirPodsPlugin;

[Plugin("AirPods 开盖弹窗", Version = "1.2.0",
    Description = "打开 AirPods 耳机仓时，像 iPhone 那样在宠物气泡里弹出耳机界面：旋转的 3D 耳机模型、左右耳机与充电仓电量、充电状态",
    SupportedPlatforms = PluginPlatforms.Windows,
    Permissions = PluginPermissions.Process | PluginPermissions.Ui | PluginPermissions.Filesystem)]
public sealed class AirPodsPlugin : PluginBase
{
    private const string KeyEnabled = "airpods_enabled";
    private const string KeyName = "airpods_name";
    private const string KeyDuration = "airpods_duration";
    private const string KeyRssi = "airpods_rssi";

    /// <summary>连续没有广播超过这么久，就认为上一轮开盖已结束（下一次广播算新的一次开盖）。</summary>
    private const int SessionGapSeconds = 20;

    /// <summary>看到「合盖」广播后，弹窗再停留这么久就收起（iPhone 也差不多一合盖就消失）。</summary>
    private static readonly TimeSpan LidCloseDismissDelay = TimeSpan.FromMilliseconds(700);

    /// <summary>点了「连接」后，最多等这么久看系统有没有把耳机连上。</summary>
    private static readonly TimeSpan ConnectWaitTimeout = TimeSpan.FromSeconds(10);

    /// <summary>点了「断开连接」后，最多等这么久看系统有没有把耳机断开。</summary>
    private static readonly TimeSpan DisconnectWaitTimeout = TimeSpan.FromSeconds(4);

    private const string FindMySuffix = " - Find My";

    /// <summary>调试预览用的假地址（真地址是 48 位，不会撞上）。</summary>
    private const ulong PreviewAddress = ulong.MaxValue;

    private readonly object _stateLock = new();
    private readonly object _namesLock = new();

    private IPluginHost? _host;
    private AdvertisementWatcher? _watcher;

    // 连接状态实时监听（跟着当前弹窗的那副耳机走）与「等连上 / 等断开」的信号
    private BluetoothConnectionMonitor? _monitor;
    private TaskCompletionSource<bool>? _connectWait;
    private TaskCompletionSource<bool>? _disconnectWait;

    // ── 开盖会话状态（广播线程读写） ──
    private bool _sessionActive;
    private bool _seenClosed;
    private DateTime _lastAdvAt = DateTime.MinValue;

    // 本轮开盖期间见过的电量：耳机拿出仓后广播里可能不再带耳机仓/另一只耳机的电量，用它们兜底
    private int? _cachedLeft;
    private int? _cachedRight;
    private int? _cachedCase;
    private bool _cachedCaseCharging;

    // ── 弹窗状态（UI 线程读写） ──
    private AirPodsBubbleCard? _card;
    private bool _popupLive;
    private DateTime _shownAt = DateTime.MinValue;
    private string _lastLoggedSummary = "";

    // 系统里已配对蓝牙设备的名字（用来取耳机的真实名字）；地址 → 名字的映射用来在一对多副耳机时区分是哪一副
    private readonly List<string> _pairedNames = new();
    private readonly Dictionary<ulong, string> _pairedNamesByAddress = new();

    public AirPodsPlugin(PluginContext context) : base(context)
    {
    }

    public override string Name => "AirPods 开盖弹窗";

    public override string Description => "打开 AirPods 耳机仓时，像 iPhone 那样在宠物气泡里弹出耳机界面";

    // ── 配置读取 ──

    private bool IsEnabled =>
        !string.Equals(GetConfig(KeyEnabled)?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    private int DurationSeconds
    {
        get
        {
            var raw = GetConfig(KeyDuration);
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? Math.Clamp(value, 2, 60)
                : 5;
        }
    }

    private int RssiThreshold
    {
        get
        {
            var raw = GetConfig(KeyRssi);
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? Math.Clamp(value, -100, -30)
                : -75;
        }
    }

    private string ConfiguredName => GetConfig(KeyName)?.Trim() ?? "";

    // ── 生命周期 ──

    public override async Task InitializeAsync(IPluginHost host)
    {
        await base.InitializeAsync(host);
        _host = host;

        host.RegisterConfig(new PluginConfigSection
        {
            Key = "airpods",
            Title = "AirPods 开盖弹窗",
            Emoji = "🎧",
            Fields = new()
            {
                new()
                {
                    Key = KeyEnabled,
                    Label = "启用开盖弹窗",
                    Type = PluginConfigFieldType.Boolean,
                    DefaultValue = "true",
                    Description = "打开 AirPods 耳机仓时自动弹出电量卡片",
                },
                new()
                {
                    Key = KeyName,
                    Label = "显示的耳机名称",
                    Type = PluginConfigFieldType.String,
                    DefaultValue = "",
                    Placeholder = "留空自动识别",
                    Description = "弹窗标题显示的名字，留空时使用系统里已配对的耳机名称",
                },
                new()
                {
                    Key = KeyDuration,
                    Label = "收起等待时间（秒）",
                    Type = PluginConfigFieldType.Number,
                    DefaultValue = "5",
                    MinValue = 2,
                    MaxValue = 60,
                    Description = "看到合盖广播会立刻收起；收不到合盖信号（比如蓝牙断了）时，按这里的秒数自动收起",
                },
                new()
                {
                    Key = KeyRssi,
                    Label = "信号强度阈值（dBm）",
                    Type = PluginConfigFieldType.Number,
                    DefaultValue = "-75",
                    MinValue = -100,
                    MaxValue = -30,
                    Description = "低于该强度的广播会被忽略，避免被旁边别人的耳机误触发；数值越大越严格",
                },
            },
        }, Name);

        host.ConfigValueChanged += OnConfigValueChanged;

        // 调试用：不在右键菜单显示，供 Agent / MCP 触发预览
        host.RegisterAction(new PluginAction
        {
            Key = "airpods_preview",
            Name = "AirPods 弹窗预览",
            Emoji = "🎧",
            Description = "弹出一次 AirPods 电量卡片（调试用）：mode=spin 仓内旋转 / arranged 取出后排列",
            Target = ActionTarget.Api,
            Parameters = new[]
            {
                new PluginActionParameter("mode", "string", "spin（默认）或 arranged", Required: false, DefaultValue: "spin"),
                new PluginActionParameter("model", "string", "3（默认）/ 1 / 2", Required: false, DefaultValue: "3"),
                new PluginActionParameter("connect", "string", "调试按钮状态：idle / connecting / connected / disconnecting / failed / unavailable", Required: false, DefaultValue: ""),
            },
            InvokeCallback = PreviewAsync,
        });

        _watcher = new AdvertisementWatcher();
        _watcher.AdvertisementReceived += OnAdvertisement;
        _watcher.PairedDeviceFound += OnPairedDevice;
        _watcher.Warning += message => Logger.Warn(message);

        if (IsEnabled)
            _watcher.Start();

        Logger.Info("AirPods 开盖弹窗已加载");
    }

    public override Task CleanupAsync()
    {
        if (Host is not null)
            Host.ConfigValueChanged -= OnConfigValueChanged;

        _watcher?.Dispose();
        _watcher = null;
        _monitor?.Dispose();
        _monitor = null;
        _connectWait = null;
        _disconnectWait = null;
        _card = null;
        _popupLive = false;
        return base.CleanupAsync();
    }

    private void OnConfigValueChanged(object? sender, string key)
    {
        if (key == KeyName)
            return;

        if (key == KeyEnabled)
        {
            if (IsEnabled)
                _watcher?.Start();
            else
                _watcher?.Stop();
        }
    }

    // ── 广播处理（后台线程） ──

    private void OnPairedDevice(string name, ulong address)
    {
        lock (_namesLock)
        {
            if (!_pairedNames.Contains(name))
                _pairedNames.Add(name);
            if (address != 0)
                _pairedNamesByAddress[address] = name;
        }
    }

    private void OnAdvertisement(AirPodsAdvertisement adv)
    {
        // 太远的 Apple 设备（别人的耳机、路过的手机）不参与判断
        if (adv.Rssi < RssiThreshold)
            return;

        bool trigger;
        AirPodsViewState view;

        lock (_stateLock)
        {
            var now = DateTime.UtcNow;
            var gapSeconds = (now - _lastAdvAt).TotalSeconds;
            var isNewSession = !_sessionActive || gapSeconds > SessionGapSeconds;

            if (isNewSession)
            {
                _sessionActive = true;
                _seenClosed = false;
                _cachedLeft = null;
                _cachedRight = null;
                _cachedCase = null;
                _cachedCaseCharging = false;
            }

            _lastAdvAt = now;
            trigger = false;

            if (adv.HasCase)
            {
                if (adv.BothInCase && !adv.LidOpened)
                {
                    // 看到关上盖子的广播：下一轮开盖要重新弹
                    if (!_seenClosed)
                        Logger.Info("检测到合盖");
                    _seenClosed = true;
                }
                else if (adv.BothInCase && adv.LidOpened && (isNewSession || _seenClosed))
                {
                    trigger = true;
                    _seenClosed = false;
                }
            }
            else if (isNewSession)
            {
                // 没有仓的型号（AirPods Max / Beats）：一批广播出现就算“打开”
                trigger = true;
            }

            // 缓存本轮见过的电量
            if (adv.LeftBattery is { } left)
                _cachedLeft = left;
            if (adv.RightBattery is { } right)
                _cachedRight = right;
            if (adv.CaseBattery is { } caseBattery)
            {
                _cachedCase = caseBattery;
                _cachedCaseCharging = adv.CaseCharging;
            }

            // 耳机拿出仓后广播里缺的电量用本轮缓存补上，避免弹窗上突然变成「—」
            view = new AirPodsViewState
            {
                ModelId = adv.ModelId,
                ModelName = adv.ModelName,
                HasCase = adv.HasCase,
                BothInCase = adv.BothInCase,
                // 广播地址是随机轮换的私有地址：按型号换算成系统里配对的经典地址（找不到就是 0）
                BluetoothAddress = BluetoothAudio.FindPairedAddressByModel(adv.ModelId),
                LidOpened = adv.LidOpened,
                LeftBattery = adv.LeftBattery ?? _cachedLeft,
                LeftCharging = adv.LeftCharging,
                RightBattery = adv.RightBattery ?? _cachedRight,
                RightCharging = adv.RightCharging,
                CaseBattery = adv.CaseBattery ?? _cachedCase,
                CaseCharging = adv.CaseBattery is null ? _cachedCaseCharging : adv.CaseCharging,
            };
        }

        Post(() => ApplyToUi(view, trigger));
    }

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
                // 用户手动关掉了或者已经自动收起：这一轮不再打扰，顺便停掉连接状态监听
                _popupLive = false;
                _monitor?.Dispose();
                _monitor = null;
                _connectWait = null;
                _disconnectWait = null;
                return;
            }

            var duration = IsLidClosed(view) ? LidCloseDismissDelay : TimeSpan.FromSeconds(DurationSeconds);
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
        _popupLive = true;
        _shownAt = DateTime.UtcNow;
        _lastLoggedSummary = "";

        var address = state.BluetoothAddress;
        card.ConnectRequested += () => _ = RequestConnectAsync(card, address);
        card.DisconnectRequested += () => _ = RequestDisconnectAsync(card, address);

        host.ShowBubbleContent(card.Root, BubbleTitle(title), duration, prioritize: true);
        Logger.Info(address == PreviewAddress
            ? $"开盖弹窗：{Describe(state)}（预览）"
            : $"开盖弹窗：{Describe(state)}（设备 {address:X12}）");

        StartConnectionMonitor(card, address);
    }

    // ── 「连接 / 断开」按钮 ──

    /// <summary>盯住这副耳机的连接状态：连上 / 断开时立刻更新按钮（不等下一次广播、不等重开弹窗）。</summary>
    private void StartConnectionMonitor(AirPodsBubbleCard card, ulong address)
    {
        _monitor?.Dispose();
        _monitor = null;
        _connectWait = null;
        _disconnectWait = null;

        if (address == PreviewAddress)
        {
            // 预览模式：按钮按可点显示
            card.SetConnectState(ConnectButtonState.Idle);
            return;
        }

        if (address == 0)
        {
            // 没在系统里找到这副耳机的配对记录：不给连接按钮
            card.SetConnectState(ConnectButtonState.Unavailable);
            return;
        }

        var monitor = new BluetoothConnectionMonitor();
        monitor.Changed += connected => OnConnectionChanged(card, connected);
        _monitor = monitor;
        monitor.Start(address);
    }

    /// <summary>后台线程回调：这副耳机的连接状态变了（true = 已连接）。</summary>
    private void OnConnectionChanged(AirPodsBubbleCard card, bool connected)
    {
        if (!ReferenceEquals(card, _card))
            return;

        if (connected)
        {
            Post(() => card.SetConnectState(ConnectButtonState.Connected));
            _connectWait?.TrySetResult(true);
        }
        else
        {
            Post(() =>
            {
                // 正在连的过程中「还没连上」不算状态变化，别把「连接中…」盖掉
                if (card.ConnectState != ConnectButtonState.Connecting)
                    card.SetConnectState(ConnectButtonState.Idle);
            });
            _disconnectWait?.TrySetResult(true);
        }
    }

    /// <summary>点了「连接」：请系统把这副耳机连上（和 Windows 设置里的连接按钮同一机制）。</summary>
    private async Task RequestConnectAsync(AirPodsBubbleCard card, ulong address)
    {
        if (address == 0 || address == PreviewAddress)
            return;

        Post(() => card.SetConnectState(ConnectButtonState.Connecting));
        Logger.Info("正在请求连接耳机…");

        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _connectWait = wait;
        try
        {
            var accepted = await BluetoothAudio.ReconnectAsync(address).ConfigureAwait(false);
            if (!accepted)
            {
                Logger.Warn("连接请求被系统拒绝（耳机没配对？没开盖？超出范围？）");
                Post(() => card.SetConnectState(ConnectButtonState.Failed));
                return;
            }

            // 系统随后自己去建连接，连上那一刻由 monitor 实时通知
            if (await WaitSignalAsync(wait, ConnectWaitTimeout).ConfigureAwait(false))
            {
                Logger.Info("耳机已连接");
            }
            else
            {
                Logger.Warn("连接超时：没等到耳机连上");
                Post(() =>
                {
                    if (card.ConnectState == ConnectButtonState.Connecting)
                        card.SetConnectState(ConnectButtonState.Failed);
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"连接耳机失败：{ex.Message}");
            Post(() => card.SetConnectState(ConnectButtonState.Failed));
        }
        finally
        {
            if (ReferenceEquals(_connectWait, wait))
                _connectWait = null;
        }
    }

    /// <summary>点了「断开连接」：请系统断开这副耳机。</summary>
    private async Task RequestDisconnectAsync(AirPodsBubbleCard card, ulong address)
    {
        if (address == 0 || address == PreviewAddress)
            return;

        Post(() => card.SetConnectState(ConnectButtonState.Disconnecting));
        Logger.Info("正在请求断开耳机…");

        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _disconnectWait = wait;
        try
        {
            var accepted = await BluetoothAudio.DisconnectAsync(address).ConfigureAwait(false);
            if (!accepted)
            {
                Logger.Warn("断开请求失败");
                Post(() => card.SetConnectState(ConnectButtonState.Connected));
                return;
            }

            if (await WaitSignalAsync(wait, DisconnectWaitTimeout).ConfigureAwait(false))
            {
                Logger.Info("耳机已断开");
            }
            else
            {
                Logger.Warn("断开超时：耳机还连着");
                Post(() =>
                {
                    if (card.ConnectState == ConnectButtonState.Disconnecting)
                        card.SetConnectState(ConnectButtonState.Connected);
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"断开耳机失败：{ex.Message}");
            Post(() => card.SetConnectState(ConnectButtonState.Connected));
        }
        finally
        {
            if (ReferenceEquals(_disconnectWait, wait))
                _disconnectWait = null;
        }
    }

    /// <summary>等 monitor 发来的状态信号，超时返回 false。</summary>
    private static async Task<bool> WaitSignalAsync(TaskCompletionSource<bool> wait, TimeSpan timeout)
    {
        var done = await Task.WhenAny(wait.Task, Task.Delay(timeout)).ConfigureAwait(false);
        return done == wait.Task && wait.Task.Result;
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

    // ── 调试预览动作（Api，不在右键菜单显示） ──

    private Task<string?> PreviewAsync(IReadOnlyDictionary<string, string?> args)
    {
        var mode = args.TryGetValue("mode", out var raw) && !string.IsNullOrWhiteSpace(raw)
            ? raw.Trim().ToLowerInvariant()
            : "spin";
        var spinning = mode != "arranged";

        var model = args.TryGetValue("model", out var rawModel) && !string.IsNullOrWhiteSpace(rawModel)
            ? rawModel.Trim()
            : "3";
        var (modelId, modelName) = model switch
        {
            "1" => ((ushort)0x2002, "AirPods (第 1 代)"),
            "2" => ((ushort)0x200F, "AirPods (第 2 代)"),
            _ => ((ushort)0x2013, "AirPods (第 3 代)"),
        };

        var state = new AirPodsViewState
        {
            ModelId = modelId,
            ModelName = modelName,
            HasCase = true,
            BothInCase = spinning,
            LidOpened = true,
            BluetoothAddress = PreviewAddress,
            LeftBattery = 100,
            LeftCharging = true,
            RightBattery = 100,
            RightCharging = spinning,
            CaseBattery = spinning ? 73 : 71,
            CaseCharging = false,
        };

        // 调试用：指定「连接」按钮显示成什么状态
        ConnectButtonState? buttonState = args.TryGetValue("connect", out var rawConnect) && !string.IsNullOrWhiteSpace(rawConnect)
            ? rawConnect.Trim().ToLowerInvariant() switch
            {
                "connecting" => ConnectButtonState.Connecting,
                "connected" => ConnectButtonState.Connected,
                "disconnecting" => ConnectButtonState.Disconnecting,
                "failed" => ConnectButtonState.Failed,
                "unavailable" => ConnectButtonState.Unavailable,
                _ => ConnectButtonState.Idle,
            }
            : null;

        return InvokeAsync<string?>(() =>
        {
            var host = _host;
            if (host is null)
                return null;

            // 预览总是重新弹一次
            _card = null;
            _popupLive = false;
            ShowCard(host, state, ResolveTitle(state.BluetoothAddress, state.ModelName), TimeSpan.FromSeconds(Math.Max(DurationSeconds, 8)));
            if (buttonState is { } requested)
                _card?.SetConnectState(requested);
            return $"已弹出 AirPods 预览（{(spinning ? "仓内旋转" : "取出排列")}）";
        });
    }
}
