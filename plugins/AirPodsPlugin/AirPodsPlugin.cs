using AirPodsPlugin.Core;
using AirPodsPlugin.Views;
using yopet.Sdk;

namespace AirPodsPlugin;

[Plugin("AirPods 开盖弹窗", Version = "1.2.0",
    Description = "打开 AirPods 耳机仓时，像 iPhone 那样在宠物气泡里弹出耳机界面：旋转的 3D 耳机模型、左右耳机与充电仓电量、充电状态",
    SupportedPlatforms = PluginPlatforms.Windows,
    Permissions = PluginPermissions.Process | PluginPermissions.Ui | PluginPermissions.Filesystem)]
public sealed partial class AirPodsPlugin : PluginBase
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
    // ── 生命周期 ──

    public override async Task InitializeAsync(IPluginHost host)
    {
        await base.InitializeAsync(host);
        _host = host;

        RegisterPreviewAction(host);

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
}
