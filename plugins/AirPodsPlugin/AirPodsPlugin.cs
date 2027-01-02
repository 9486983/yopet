using System.Globalization;
using AirPodsPlugin.Core;
using AirPodsPlugin.Views;
using yopet.Sdk;

namespace AirPodsPlugin;

[Plugin("AirPods 开盖弹窗", Version = "1.1.0",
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

    private const string FindMySuffix = " - Find My";

    private readonly object _stateLock = new();
    private readonly object _namesLock = new();

    private IPluginHost? _host;
    private AdvertisementWatcher? _watcher;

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

    // 系统里已配对蓝牙设备的名字（扫描组件上报，用来取耳机的真实名字）
    private readonly List<string> _pairedNames = new();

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
                    Description = "耳机仓关上、不再收到广播后，弹窗再停留多久自动收起",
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

    private void OnPairedDevice(string name)
    {
        lock (_namesLock)
        {
            if (_pairedNames.Contains(name))
                return;
            _pairedNames.Add(name);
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

            var title = ResolveTitle(view.ModelName);
            var duration = TimeSpan.FromSeconds(DurationSeconds);

            if (trigger || _card is null)
            {
                ShowCard(host, view, title, duration);
                return;
            }

            if (!_popupLive)
                return;

            // 弹窗还开着：原地刷新电量并把停留时间顺延
            var stillShowing = _card.IsAttached;
            if (!stillShowing && (DateTime.UtcNow - _shownAt).TotalSeconds > 2)
            {
                // 用户手动关掉了或者已经自动收起：这一轮不再打扰
                _popupLive = false;
                return;
            }

            _card.Update(view);
            host.ShowBubbleContent(_card.Root, BubbleTitle(title), duration, prioritize: true);
        }
        catch (Exception ex)
        {
            Logger.Warn($"显示 AirPods 弹窗失败：{ex.Message}");
        }
    }

    private void ShowCard(IPluginHost host, AirPodsViewState state, string title, TimeSpan duration)
    {
        var card = new AirPodsBubbleCard(state);
        _card = card;
        _popupLive = true;
        _shownAt = DateTime.UtcNow;
        _lastLoggedSummary = "";

        host.ShowBubbleContent(card.Root, BubbleTitle(title), duration, prioritize: true);
        Logger.Info($"开盖弹窗：{Describe(state)}");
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

    private string ResolveTitle(string modelName)
    {
        var configured = ConfiguredName;
        if (configured.Length > 0)
            return configured;

        lock (_namesLock)
        {
            foreach (var name in _pairedNames)
            {
                if (name.EndsWith(FindMySuffix, StringComparison.OrdinalIgnoreCase))
                {
                    var stripped = name[..^FindMySuffix.Length].Trim();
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

    // ── 调试预览动作（Api，不在右键菜单显示） ──

    private Task<string?> PreviewAsync(IReadOnlyDictionary<string, string?> args)
    {
        var mode = args.TryGetValue("mode", out var raw) && !string.IsNullOrWhiteSpace(raw)
            ? raw.Trim().ToLowerInvariant()
            : "spin";
        var spinning = mode != "arranged";

        var state = new AirPodsViewState
        {
            ModelId = 0x2013,
            ModelName = "AirPods (第 3 代)",
            HasCase = true,
            BothInCase = spinning,
            LeftBattery = 100,
            LeftCharging = true,
            RightBattery = 100,
            RightCharging = spinning,
            CaseBattery = spinning ? 73 : 71,
            CaseCharging = false,
        };

        return InvokeAsync<string?>(() =>
        {
            var host = _host;
            if (host is null)
                return null;

            // 预览总是重新弹一次
            _card = null;
            _popupLive = false;
            ShowCard(host, state, ResolveTitle(state.ModelName), TimeSpan.FromSeconds(Math.Max(DurationSeconds, 8)));
            return $"已弹出 AirPods 预览（{(spinning ? "仓内旋转" : "取出排列")}）";
        });
    }
}
