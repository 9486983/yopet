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
    private const string KeyClickPage = "airpods_click_page";
    private const string KeyAutoDisconnect = "airpods_auto_disconnect";
    private const string KeyAudioNudge = "airpods_audio_nudge";

    /// <summary>连续没有广播超过这么久，就认为上一轮开盖已结束（下一次广播算新的一次开盖）。</summary>
    private const int SessionGapSeconds = 20;

    /// <summary>看到「合盖」广播后，弹窗再停留这么久就收起（iPhone 也差不多一合盖就消失）。</summary>
    private static readonly TimeSpan LidCloseDismissDelay = TimeSpan.FromMilliseconds(700);

    /// <summary>点了「连接」后，最多等这么久看系统有没有把耳机连上。</summary>
    private static readonly TimeSpan ConnectWaitTimeout = TimeSpan.FromSeconds(10);

    /// <summary>点了「断开连接」后，最多等这么久看系统有没有把耳机断开。</summary>
    private static readonly TimeSpan DisconnectWaitTimeout = TimeSpan.FromSeconds(4);

    /// <summary>放回仓合盖后等这么久才自动断开（给「合上又马上开盖」留一点反悔时间）。</summary>
    private static readonly TimeSpan AutoDisconnectDelay = TimeSpan.FromMilliseconds(1200);

    private const string FindMySuffix = " - Find My";

    /// <summary>调试预览用的假地址（真地址是 48 位，不会撞上）。</summary>
    private const ulong PreviewAddress = ulong.MaxValue;

    private readonly object _stateLock = new();
    private readonly object _namesLock = new();

    private IPluginHost? _host;
    private AdvertisementWatcher? _watcher;

    // 插件级：哪几副 AirPods 现在连着电脑（常驻监听，不跟着弹窗开关）
    private AirPodsConnectionTracker? _tracker;

    // 自动断开的自增令牌：任何「开盖 / 取出耳机」的广播都会自增它，作废还没执行的自动断开
    private int _autoDisconnectSeq;

    // 每次「已连接」自增：旧的「等音频端点就绪」观察循环看到它变了就退出
    private int _connectSessionSeq;
    // 本轮连接后是否已经看到「耳机取出」（取出之后才去催音频端点），以及取出的时刻（Tick）
    private volatile bool _budsTakenOut;
    private long _budsTakenOutAt;

    // 「等连上 / 等断开」的信号（点了按钮之后等状态事件）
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
    private ulong _cardAddress;               // 当前页面属于哪副耳机
    private bool _popupLive;
    private DateTime _shownAt = DateTime.MinValue;
    private DateTime? _clickDismissAt;        // 单击打开的页面：到这个时刻自动收起（广播只刷数据，不续命）
    private string _lastLoggedSummary = "";

    // 每副耳机最近一次广播的状态（单击宠物弹页面时用；也用于「开机就连着、没开过盖」之外的情况）
    private readonly Dictionary<ulong, AirPodsViewState> _lastViews = new();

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

    /// <summary>已连接时，单击宠物弹出 AirPods 页面。</summary>
    private bool IsClickPageEnabled =>
        !string.Equals(GetConfig(KeyClickPage)?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>耳机放回仓并合盖后，自动让电脑断开（声音立刻切回其他音响）。</summary>
    private bool IsAutoDisconnectEnabled =>
        !string.Equals(GetConfig(KeyAutoDisconnect)?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>连上后催音频端点早点就绪（让声音尽快切到耳机）。</summary>
    private bool IsAudioNudgeEnabled =>
        !string.Equals(GetConfig(KeyAudioNudge)?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>耳机取出后等这么久才催音频端点：给「戴上耳机」留时间，避免刚切过去又因入耳检测再折腾一次链路。</summary>
    private const int AudioNudgeSettleMs = 2500;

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
                new()
                {
                    Key = KeyClickPage,
                    Label = "已连接时单击宠物显示页面",
                    Type = PluginConfigFieldType.Boolean,
                    DefaultValue = "true",
                    Description = "AirPods 连着电脑时，单击宠物弹出 AirPods 电量页面（按「收起等待时间」自动收起）；没连接时单击照常",
                },
                new()
                {
                    Key = KeyAutoDisconnect,
                    Label = "放回仓合盖后立刻断开",
                    Type = PluginConfigFieldType.Boolean,
                    DefaultValue = "true",
                    Description = "耳机放回仓并合上盖子后，马上让电脑断开蓝牙（不用等耳机自己慢慢断），声音立刻切回其他音响",
                },
                new()
                {
                    Key = KeyAudioNudge,
                    Label = "连上后催音频端点就绪",
                    Type = PluginConfigFieldType.Boolean,
                    DefaultValue = "true",
                    Description = "蓝牙连上后主动催 Windows 把耳机音频端点早点建好，声音就能更快切到耳机",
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

        // 插件级连接状态跟踪：已配对的 AirPods 全部挂上监听（之后广播里见到的地址也会补挂）
        _tracker = new AirPodsConnectionTracker();
        _tracker.Changed += OnTrackedConnectionChanged;
        foreach (var (_, address) in BluetoothAudio.FindPairedAirPods())
            _tracker.Track(address);

        // 「已连接时单击宠物弹 AirPods 页面」：认领型处理器 —— 已连接就接管这次单击，没连接返回 false 让别人照常响应
        Events.RegisterClaim(EventNames.PetClicked, ClaimPetClick);

        Logger.Info("AirPods 开盖弹窗已加载");
    }

    public override Task CleanupAsync()
    {
        if (Host is not null)
            Host.ConfigValueChanged -= OnConfigValueChanged;

        _watcher?.Dispose();
        _watcher = null;
        _tracker?.Dispose();
        _tracker = null;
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
        bool inCaseClosed = false;
        bool lidJustClosed = false;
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
                inCaseClosed = adv.BothInCase && !adv.LidOpened;
                if (inCaseClosed)
                {
                    // 看到关上盖子的广播：下一轮开盖要重新弹
                    if (!_seenClosed)
                    {
                        Logger.Info("检测到合盖");
                        lidJustClosed = true;
                    }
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

            // 每副耳机最近一次状态：单击宠物弹页面时用它
            if (view.BluetoothAddress != 0)
                _lastViews[view.BluetoothAddress] = view;

            if (adv.HasCase && !adv.BothInCase && !_budsTakenOut)
            {
                // 先写时刻再立标志：观察循环看到标志为 true 时，时刻一定已经写好
                _budsTakenOutAt = Environment.TickCount64;
                _budsTakenOut = true;
            }
        }

        // 广播里见到的地址也挂上连接监听（幂等；0 会被忽略）
        _tracker?.Track(view.BluetoothAddress);

        if (inCaseClosed)
        {
            // 耳机放回仓并合上盖子（新一轮合盖）：稍后帮系统把蓝牙断开
            if (lidJustClosed)
                ScheduleAutoDisconnect(view.BluetoothAddress);
        }
        else
        {
            // 开盖 / 耳机取出：作废还没执行的自动断开
            Interlocked.Increment(ref _autoDisconnectSeq);
        }

        Post(() => ApplyToUi(view, trigger));
    }

    /// <summary>
    /// 耳机放回仓并合上盖子：等一小会儿（给「合上又马上开盖」留反悔时间）就帮系统断开蓝牙。
    /// 不帮的话 AirPods 自己要拖二十来秒才断，这段时间声音还卡在耳机上没切回别的音响。
    /// </summary>
    private void ScheduleAutoDisconnect(ulong address)
    {
        if (address == 0 || !IsEnabled || !IsAutoDisconnectEnabled)
            return;

        var tracker = _tracker;
        if (tracker is null || !tracker.IsConnected(address))
            return; // 没连着就不折腾

        var seq = Interlocked.Increment(ref _autoDisconnectSeq);
        Logger.Info("耳机放回仓并合盖：稍后自动断开蓝牙");

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AutoDisconnectDelay).ConfigureAwait(false);
                // 期间开盖 / 取出耳机 → 取消
                if (Volatile.Read(ref _autoDisconnectSeq) != seq || !tracker.IsConnected(address))
                    return;

                Logger.Info("自动断开耳机（放回仓合盖）");
                if (!await BluetoothAudio.DisconnectAsync(address).ConfigureAwait(false))
                    Logger.Warn("自动断开请求失败");
            }
            catch (Exception ex)
            {
                Logger.Warn($"自动断开耳机失败：{ex.Message}");
            }
        });
    }

    /// <summary>
    /// 蓝牙 ACL 连上之后，Windows 还要过好一会儿（实测 7~11 秒）才把 A2DP 音频端点拉起来，
    /// 系统要等端点 ACTIVE 才会把默认输出切过来。这里在耳机**取出仓之后**盯着端点，
    /// 没就绪就隔一会用 ONESHOT_RECONNECT 催一下（和「连接」按钮同一机制）。
    /// 不在仓里就催：那会让默认输出提前切过去，等戴上耳机链路再折腾一次，有些播放器（如 Apple Music）会哑掉。
    /// </summary>
    private void StartAudioNudge(ulong address)
    {
        if (address == 0 || !IsEnabled || !IsAudioNudgeEnabled)
            return;

        var seq = Interlocked.Increment(ref _connectSessionSeq);
        _budsTakenOut = false;

        _ = Task.Run(async () =>
        {
            var kicks = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (watch.ElapsedMilliseconds < 15000)
                {
                    if (Volatile.Read(ref _connectSessionSeq) != seq)
                        return;
                    if (!(_tracker?.IsConnected(address) ?? false))
                        return;

                    if (await BluetoothAudio.IsAudioEndpointActiveAsync(address).ConfigureAwait(false))
                    {
                        Logger.Info($"音频端点就绪：连接后 {watch.ElapsedMilliseconds} ms（催了 {kicks} 次）");
                        return;
                    }

                    if (_budsTakenOut
                        && Environment.TickCount64 - Volatile.Read(ref _budsTakenOutAt) >= AudioNudgeSettleMs)
                    {
                        kicks++;
                        var accepted = await BluetoothAudio.ReconnectAsync(address).ConfigureAwait(false);
                        Logger.Info($"催音频端点第 {kicks} 次（{(accepted ? "已受理" : "被拒")}，连接后 {watch.ElapsedMilliseconds} ms）");
                        await Task.Delay(900).ConfigureAwait(false);
                    }
                    else
                    {
                        await Task.Delay(250).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"音频端点观察失败：{ex.Message}");
            }
        });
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

    // ── 「连接 / 断开」按钮 ──

    /// <summary>按常驻连接跟踪器的当前状态，给卡片上的按钮设好初始显示。</summary>
    private void BindCardConnectState(AirPodsBubbleCard card, ulong address)
    {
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

        card.SetConnectState(_tracker?.IsConnected(address) == true
            ? ConnectButtonState.Connected
            : ConnectButtonState.Idle);
    }

    /// <summary>后台线程回调：某副耳机的连接状态变了（true = 已连接）。</summary>
    private void OnTrackedConnectionChanged(ulong address, bool connected)
    {
        Logger.Info(connected ? $"耳机已连接（{address:X12}）" : $"耳机已断开（{address:X12}）");

        if (connected)
            StartAudioNudge(address);
        else
            Interlocked.Increment(ref _connectSessionSeq); // 断开：停掉还在跑的观察循环

        var card = _card;
        if (card is not null && _cardAddress == address)
        {
            if (connected)
            {
                Post(() => card.SetConnectState(ConnectButtonState.Connected));
            }
            else
            {
                Post(() =>
                {
                    // 正在连的过程中「还没连上」不算状态变化，别把「连接中…」盖掉
                    if (card.ConnectState != ConnectButtonState.Connecting)
                        card.SetConnectState(ConnectButtonState.Idle);
                });
            }
        }

        if (address == _cardAddress)
        {
            if (connected)
                _connectWait?.TrySetResult(true);
            else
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
