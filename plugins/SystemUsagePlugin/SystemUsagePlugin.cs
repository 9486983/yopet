using yopet.Sdk;

namespace SystemUsagePlugin;

/// <summary>
/// 系统资源监控插件 —— 鼠标悬浮在宠物上时，通过气泡组件（<see cref="IPluginHost.ShowThought"/>）
/// 展示 CPU 与运行内存占用（硬盘忽略），无需修改任何主程序 UI 代码。
///
/// 参考 RunCat365 的 usage 模块设计，做了跨平台处理（Windows / Linux / macOS）：
///   - 无需任何配置项；
///   - 通过统一插件事件池订阅 <see cref="EventNames.PetHoverEntered"/> / <see cref="EventNames.PetHoverExited"/>，
///     悬浮进入时启动周期刷新并展示气泡，离开时停止；
///   - 与其它插件同时注册悬浮事件时，由事件池做冲突提示。
/// </summary>
[Plugin("系统资源监控", Version = "1.0.0",
    Description = "鼠标悬浮在宠物上时展示 CPU 与内存占用（跨平台，无需配置）",
    SupportedPlatforms = PluginPlatforms.All,
    Permissions = PluginPermissions.Filesystem | PluginPermissions.Ui | PluginPermissions.Scheduler)]
public class SystemUsagePlugin : PluginBase
{
    public SystemUsagePlugin(PluginContext context)
        : base(context)
    {
    }

    public override string Name => T("Name");

    private SystemUsageService? _service;
    private SystemUsageCard? _card;
    private volatile bool _hoverActive;

    private const string RefreshJobId = "system_usage_refresh";
    private static readonly TimeSpan BubbleDuration = TimeSpan.FromSeconds(8);

    /// <summary>悬浮期间气泡刷新间隔</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1.5);

    public override async Task InitializeAsync(IPluginHost host)
    {
        await base.InitializeAsync(host);
        _service = new SystemUsageService();

        // 插件级事件池会自动绑定插件名，并在卸载时自动反注册
        Events.Register(EventNames.PetHoverEntered, new Action(OnHoverEntered));
        Events.Register(EventNames.PetHoverExited, new Action(OnHoverExited));

        // 固定注册一个轮询任务，悬浮状态只切开关，避免每次 hover/click 反复注册注销刷日志
        Scheduler.RegisterInterval(
            RefreshJobId,
            RefreshInterval,
            () =>
            {
                if (_hoverActive) Refresh();
                return Task.CompletedTask;
            },
            "🖥️ 系统资源悬浮刷新",
            runImmediately: false);
    }

    public override Task CleanupAsync()
    {
        _hoverActive = false;
        Scheduler.Unregister(RefreshJobId);
        _service?.Dispose();
        _service = null;
        _card = null;
        return base.CleanupAsync();
    }

    /// <summary>鼠标进入宠物：立即展示一次；周期刷新由初始化时注册的固定任务负责</summary>
    private void OnHoverEntered()
    {
        if (_hoverActive) return;
        _hoverActive = true;
        Refresh();
    }

    /// <summary>鼠标离开宠物：只关闭刷新开关，不反复操作调度器（气泡由气泡组件自动隐藏）</summary>
    private void OnHoverExited()
    {
        _hoverActive = false;
    }

    /// <summary>采集系统占用并通过自定义气泡卡片展示</summary>
    private void Refresh()
    {
        if (_service == null || Host == null) return;

        double cpu, memPercent;
        long memTotal, memUsed;
        try
        {
            (cpu, memPercent, memTotal, memUsed) = _service.Read();
        }
        catch
        {
            return;
        }

        // 控件创建/更新与气泡展示都必须回到 UI 线程（定时刷新在后台线程执行）
        Post(() =>
        {
            if (_service == null || Host == null) return;
            try
            {
                _card ??= new SystemUsageCard(T);
                _card.Update(cpu, memPercent, memUsed, memTotal);
                Host.ShowBubbleContent(_card.Root, Name, BubbleDuration);
            }
            catch
            {
                // 收起/卸载瞬间失败时静默跳过本次刷新
            }
        });
    }
}
