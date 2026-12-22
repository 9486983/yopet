using yopet.Core.Models;
using yopet.Sdk;

namespace SystemUsagePlugin;

/// <summary>
/// 系统资源监控插件 —— 按配置的触发方式（默认单击宠物）通过气泡卡片展示 CPU 与运行内存占用。
///
///   - 触发方式可在统一设置页「系统资源监控」中修改（单击 / 双击 / 鼠标悬浮），即时生效；
///   - 单击/双击触发时展示卡片并在气泡存续期间按 1.5s 刷新，气泡收起后停止刷新；
///   - 悬浮模式保留旧的进入开始、离开停止行为；
///   - 订阅事件时声明 <see cref="EventChannelCatalog.UiBubble"/> 效果通道：与后台脚本（Automation）
///     不冲突，只有同样抢占气泡展示的插件才会触发全局事件冲突提示。
/// </summary>
[Plugin("系统资源监控", Version = "1.0.0",
    Description = "按配置的触发方式展示 CPU 与内存占用（跨平台）",
    SupportedPlatforms = PluginPlatforms.All,
    Permissions = PluginPermissions.Filesystem | PluginPermissions.Ui | PluginPermissions.Scheduler)]
public class SystemUsagePlugin : PluginBase
{
    public SystemUsagePlugin(PluginContext context)
        : base(context)
    {
    }

    public override string Name => T("Name");

    private const string ConfigSectionKey = "system_usage";
    private const string TriggerConfigKey = "system_usage_trigger";

    private SystemUsageService? _service;
    private SystemUsageCard? _card;
    private volatile bool _refreshActive;
    private bool _bubbleShown;
    private bool _eventsRegistered;
    private string _activeTrigger = EventNames.PetClicked;
    private CancellationTokenSource? _clickSessionCts;

    private const string RefreshJobId = "system_usage_refresh";
    private static readonly TimeSpan BubbleDuration = TimeSpan.FromSeconds(8);

    /// <summary>刷新间隔</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1.5);

    private bool IsHoverTrigger => _activeTrigger == EventNames.PetHoverEntered;

    public override async Task InitializeAsync(IPluginHost host)
    {
        await base.InitializeAsync(host);

        _service = new SystemUsageService();

        host.RegisterConfig(BuildConfigSection());
        host.RegisterAction(new PluginAction
        {
            Name = T("SettingsAction"),
            Emoji = "⚙️",
            Description = T("SettingsActionDesc"),
            Display = LocalizedDisplay.Of(
                name: () => T("SettingsAction"),
                description: () => T("SettingsActionDesc")),
            Target = ActionTarget.ContextMenu,
            Callback = () =>
            {
                Host?.ShowConfigDialog(ConfigSectionKey);
                return Task.CompletedTask;
            },
        });

        host.ConfigValueChanged += OnConfigValueChanged;
        ApplyTrigger(GetConfig(TriggerConfigKey));

        // 固定注册一个轮询任务，触发状态只切开关，避免每次触发反复注册注销调度器
        Scheduler.RegisterInterval(
            RefreshJobId,
            RefreshInterval,
            () =>
            {
                if (_refreshActive) Refresh(showBubble: IsHoverTrigger, prioritize: false);
                return Task.CompletedTask;
            },
            "🖥️ 系统资源占用刷新",
            runImmediately: false);
    }

    public override Task CleanupAsync()
    {
        if (Host != null)
            Host.ConfigValueChanged -= OnConfigValueChanged;
        CancelClickSession();
        _refreshActive = false;
        Scheduler.Unregister(RefreshJobId);
        _service?.Dispose();
        _service = null;
        _card = null;
        return base.CleanupAsync();
    }

    private PluginConfigSection BuildConfigSection() => new()
    {
        Key = ConfigSectionKey,
        Title = Name,
        Emoji = "💻",
        Fields =
        {
            new PluginConfigField
            {
                Key = TriggerConfigKey,
                Label = T("TriggerLabel"),
                Type = PluginConfigFieldType.Dropdown,
                DefaultValue = EventNames.PetClicked,
                Description = T("TriggerDesc"),
                Options = new()
                {
                    new PluginConfigOption { Value = EventNames.PetClicked, Label = T("TriggerClick") },
                    new PluginConfigOption { Value = EventNames.PetDoubleClicked, Label = T("TriggerDoubleClick") },
                    new PluginConfigOption { Value = EventNames.PetHoverEntered, Label = T("TriggerHover") },
                },
            },
        },
    };

    private void OnConfigValueChanged(object? sender, string key)
    {
        if (!string.Equals(key, TriggerConfigKey, StringComparison.OrdinalIgnoreCase)) return;
        Post(() => ApplyTrigger(GetConfig(TriggerConfigKey)));
    }

    private static string NormalizeTrigger(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return EventNames.PetClicked;
        var trimmed = value.Trim();
        return trimmed is EventNames.PetClicked or EventNames.PetDoubleClicked or EventNames.PetHoverEntered
            ? trimmed
            : EventNames.PetClicked;
    }

    /// <summary>切换触发事件：注销旧订阅、清理当前刷新状态、按新触发方式重新订阅。</summary>
    private void ApplyTrigger(string? rawTrigger)
    {
        if (_service == null) return;
        CancelClickSession();
        _refreshActive = false;
        _bubbleShown = false;

        if (_eventsRegistered)
        {
            Events.Unregister(EventNames.PetClicked);
            Events.Unregister(EventNames.PetDoubleClicked);
            Events.Unregister(EventNames.PetHoverEntered);
            Events.Unregister(EventNames.PetHoverExited);
        }

        _activeTrigger = NormalizeTrigger(rawTrigger);
        if (IsHoverTrigger)
        {
            Events.Register(EventNames.PetHoverEntered, new Action(OnHoverEntered), EventChannelCatalog.UiBubble);
            Events.Register(EventNames.PetHoverExited, new Action(OnHoverExited), EventChannelCatalog.UiBubble);
        }
        else
        {
            Events.Register(_activeTrigger, new Action(OnTriggerPressed), EventChannelCatalog.UiBubble);
        }
        _eventsRegistered = true;
    }

    private void OnTriggerPressed()
    {
        if (_service == null) return;

        CancelClickSession();
        var cts = new CancellationTokenSource();
        _clickSessionCts = cts;

        _bubbleShown = false;
        _refreshActive = true;
        Refresh(showBubble: true, prioritize: true);
        _ = EndClickSessionAsync(cts.Token);
    }

    private async Task EndClickSessionAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(BubbleDuration, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!token.IsCancellationRequested)
            _refreshActive = false;
    }

    private void CancelClickSession()
    {
        var cts = _clickSessionCts;
        _clickSessionCts = null;
        if (cts == null) return;
        cts.Cancel();
        cts.Dispose();
    }

    /// <summary>鼠标进入宠物（仅悬浮触发模式）：立即展示一次并开启周期刷新</summary>
    private void OnHoverEntered()
    {
        if (!IsHoverTrigger || _refreshActive) return;
        _refreshActive = true;
        _bubbleShown = false;
        Refresh(showBubble: true, prioritize: false);
    }

    /// <summary>鼠标离开宠物（仅悬浮触发模式）：只关闭刷新开关，气泡由气泡组件自动隐藏</summary>
    private void OnHoverExited()
    {
        if (IsHoverTrigger)
            _refreshActive = false;
    }

    /// <summary>采集系统占用并通过自定义气泡卡片展示</summary>
    private void Refresh(bool showBubble, bool prioritize)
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
                if (showBubble || !_bubbleShown)
                {
                    Host.ShowBubbleContent(_card.Root, Name, BubbleDuration, prioritize);
                    _bubbleShown = true;
                }
            }
            catch
            {
                // 收起/卸载瞬间失败时静默跳过本次刷新
            }
        });
    }
}
