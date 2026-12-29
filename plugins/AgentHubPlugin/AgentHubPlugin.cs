using AgentHubPlugin.Modules;
using AgentHubPlugin.Views;
using McpPlugin.Tools;
using yopet.Core.Models;
using yopet.Sdk;

namespace AgentHubPlugin;

/// <summary>
/// Agent 中心 —— 原 AgentHooksPlugin（活动监测）、AiQuotaPlugin（订阅额度）、McpPlugin（MCP 网关）三合一。
/// 一个入口、一份配置（沿用全部旧配置键，零迁移）、一次生命周期；内部按模块拆分，
/// 任一模块初始化失败不影响其余两块。
/// </summary>
[Plugin("Agent 中心", Version = "1.0.0",
    Description = "Agent 活动监测、订阅额度看板与 MCP 网关，一个入口管齐",
    // 跨平台：Agent 探测 / 额度 / MCP / UI 均跨平台；仅 Reasonix 的钩子脚本仍是 Windows PowerShell（见 ReasonixHookProvider）
    SupportedPlatforms = PluginPlatforms.All,
    Permissions = PluginPermissions.Network | PluginPermissions.Filesystem | PluginPermissions.Ui
                | PluginPermissions.Scheduler | PluginPermissions.Process | PluginPermissions.Clipboard)]
public sealed class AgentHubPlugin : PluginBase
{
    /// <summary>合并后的插件 ID；也是 <c>IAiChatService</c> 能力注册的稳定归属（不随界面语言变化）。</summary>
    public const string OwnerId = "AgentHubPlugin";

    private const string HubRefreshJobId = QuotaModule.DashboardRefreshJobId;

    private readonly AgentHooksModule _hooks;
    private readonly QuotaModule _quota;
    private readonly McpModule _mcp;

    private IPluginHost? _host;

    public AgentHubPlugin(PluginContext context, IPluginCatalog catalog)
        : base(context)
    {
        _hooks = new AgentHooksModule(context);
        _quota = new QuotaModule(context);
        _mcp = new McpModule(context, catalog);
    }

    public override string Name => T("Name");

    public override string Description => T("Description");

    // ──────────────────────────────────────────────
    //  生命周期
    // ──────────────────────────────────────────────

    public override async Task InitializeAsync(IPluginHost host)
    {
        _host = host;
        await base.InitializeAsync(host);

        RegisterHubConfig(host);

        // 每块独立 try/catch：一个模块初始化失败，其余两块照常工作
        TryInitialize("Agent 活动", () => _hooks.Initialize(host, Name));
        TryInitialize("订阅额度", () => _quota.Initialize(host, Name));
        TryInitialize("MCP 服务", () => _mcp.Initialize(host, HubTools.Create(
            () => _quota.GetSummaryJsonAsync(),
            () => _hooks.GetStatusJson())));

        host.RegisterAction(new PluginAction
        {
            Key = "agent_hub",
            Name = T("ActionName"),
            Emoji = "🤖",
            Description = T("ActionDesc"),
            Group = T("Group"),
            Display = LocalizedDisplay.Of(
                name: () => T("ActionName"),
                group: () => T("Group"),
                description: () => T("ActionDesc")),
            Target = ActionTarget.ContextMenu,
            Callback = () => ShowHubAsync(),
        });

        // 右键菜单「额度看板 / Quota Board」：复用定时查询的气泡汇总，直接弹自定义气泡
        host.RegisterAction(new PluginAction
        {
            Key = "quota_board",
            Name = _quota.Localizer.Get("DashboardAction"),
            Emoji = "📊",
            Description = _quota.Localizer.Get("DashboardDesc"),
            Group = _quota.Localizer.Get("Group"),
            Display = LocalizedDisplay.Of(
                name: () => _quota.Localizer.Get("DashboardAction"),
                group: () => _quota.Localizer.Get("Group"),
                description: () => _quota.Localizer.Get("DashboardDesc")),
            Target = ActionTarget.ContextMenu,
            Callback = () => _quota.QueryAllAsync(silent: false, showSkeleton: true),
        });

        Logger.Info($"Agent 中心已加载（活动监测 · 订阅额度 · MCP 服务{DescribeModules()}）");
    }

    private void TryInitialize(string moduleName, Action initialize)
    {
        try
        {
            initialize();
        }
        catch (Exception ex)
        {
            Logger.Error($"模块「{moduleName}」初始化失败，其余模块继续工作", ex);
        }
    }

    private string DescribeModules()
    {
        var off = new List<string>();
        if (!_hooks.IsEnabled) off.Add("活动监测");
        if (!_quota.IsEnabled) off.Add("订阅额度");
        if (!_mcp.IsEnabled) off.Add("MCP");
        return off.Count == 0 ? "" : $"；已关闭: {string.Join(" / ", off)}";
    }

    public override async Task CleanupAsync()
    {
        Scheduler.Unregister(HubRefreshJobId);
        _hooks.Dispose();
        _quota.Dispose();
        await _mcp.DisposeAsync();
        _host = null;
        await base.CleanupAsync();
    }

    // ──────────────────────────────────────────────
    //  配置：一个 agent_hub 分区（模块开关 + MCP 端口）
    // ──────────────────────────────────────────────

    private void RegisterHubConfig(IPluginHost host)
    {
        var fields = new List<PluginConfigField>
        {
            new()
            {
                Key = AgentHooksModule.EnabledKey,
                Label = T("HooksSwitchLabel"),
                Type = PluginConfigFieldType.Boolean,
                DefaultValue = "true",
                Description = T("HooksSwitchDesc"),
            },
            new()
            {
                Key = QuotaModule.EnabledKey,
                Label = T("QuotaSwitchLabel"),
                Type = PluginConfigFieldType.Boolean,
                DefaultValue = "true",
                Description = T("QuotaSwitchDesc"),
            },
            new()
            {
                Key = McpModule.EnabledKey,
                Label = T("McpSwitchLabel"),
                Type = PluginConfigFieldType.Boolean,
                DefaultValue = "true",
                Description = T("McpSwitchDesc"),
            },
            new()
            {
                Key = McpModule.PortKey,
                Label = T("McpPortLabel"),
                Type = PluginConfigFieldType.Number,
                DefaultValue = McpModule.DefaultPort.ToString(),
                MinValue = 1024,
                MaxValue = 65535,
                Description = T("McpPortDesc"),
            },
        };

        host.RegisterConfig(new PluginConfigSection
        {
            Key = "agent_hub",
            Title = T("SectionTitle"),
            Emoji = "🤖",
            Groups = new List<PluginConfigGroup>
            {
                new()
                {
                    Title = T("GroupModules"),
                    Emoji = "🧩",
                    Description = T("GroupModulesDesc"),
                    FieldKeys = [AgentHooksModule.EnabledKey, QuotaModule.EnabledKey, McpModule.EnabledKey],
                },
                new()
                {
                    Title = T("GroupMcp"),
                    Emoji = "🔌",
                    Description = T("GroupMcpDesc"),
                    FieldKeys = [McpModule.PortKey],
                },
            },
            Fields = fields,
        }, Name);
    }

    // ──────────────────────────────────────────────
    //  单一入口：Agent 中心页面
    // ──────────────────────────────────────────────

    private async Task ShowHubAsync(HubTab initialTab = HubTab.Overview)
    {
        var host = _host;
        if (host == null) return;

        AgentHubView? view = null;
        view = new AgentHubView(
            localize: T,
            hooksLocalize: key => _hooks.Localizer.Get(key),
            quotaLocalize: key => _quota.Localizer.Get(key),
            loadAgents: () => _hooks.LoadCards(),
            toggleAgent: id => _hooks.ToggleProviderById(id),
            openAgentSettings: id => _hooks.OpenProviderSettings(id),
            isHooksEnabled: () => _hooks.IsEnabled,
            refreshAgents: () => _hooks.RefreshDetection(),
            loadQuota: () => _quota.LoadCardsAsync(),
            openQuotaSettings: () => host.ShowConfigDialog("deepseek"),
            getMcpStatus: () => _mcp.GetStatus(),
            setMcpEnabled: async enabled =>
            {
                // 新旧两个键一起写，避免旧配置里的 mcp_enabled=false 把新开关卡住
                host.SetConfig(McpModule.EnabledKey, enabled ? "true" : "false");
                host.SetConfig(McpModule.LegacyEnabledKey, enabled ? "true" : "false");
                await _mcp.ApplyConfigAsync();
            },
            openHubSettings: () => host.ShowConfigDialog("agent_hub"),
            onInitialLoadCompleted: () =>
            {
                // 首次加载完成后再开始 15s 静默刷新：统一走插件调度器，不另建 Timer
                Scheduler.RegisterInterval(
                    HubRefreshJobId,
                    TimeSpan.FromSeconds(15),
                    () => Dispatcher.InvokeAsync(
                        () => view is null ? Task.CompletedTask : view.AutoRefreshAsync()),
                    T("DashboardAutoRefreshDesc"),
                    runImmediately: false);
            },
            initialTab: initialTab);

        try
        {
            await host.ShowCustomViewAsync(view, T("ViewTitle"));
        }
        finally
        {
            // 中心页面关闭后停止轮询
            Scheduler.Unregister(HubRefreshJobId);
        }
    }

    // ──────────────────────────────────────────────
    //  Agent 可调用的 Api 动作（MCP / invoke_action 共用）
    // ──────────────────────────────────────────────

    [McpAction("get_quota",
        Name = "订阅额度",
        Description = "查询 DeepSeek 余额与 OpenCode Go 订阅用量的当前摘要（JSON）。不需要参数。")]
    public Task<string> GetQuotaAsync() => _quota.GetSummaryJsonAsync();

    [McpAction("get_agent_status",
        Name = "Agent 状态",
        Description = "返回各本机 Agent（reasonix / claude / opencode / alma / dsh）是否启用监测、是否在运行、是否正在工作（JSON）。不需要参数。")]
    public string GetAgentStatus() => _hooks.GetStatusJson();
}
