using System.Text.Json.Nodes;
using AgentHooksPlugin;
using AgentHooksPlugin.Views;
using yopet.Sdk;

namespace AgentHubPlugin.Modules;

/// <summary>
/// Agent 活动监测模块（原 AgentHooksPlugin）—— 统一管理 Reasonix / Claude Code / opencode / Alma 的 Hooks 监听。
/// 不再实现 IPlugin：生命周期由 <see cref="AgentHubPlugin"/> 统一驱动；
/// 保留原命名空间与词条前缀（<c>Localization.AgentHooksPlugin.*</c>），旧配置零迁移。
/// </summary>
internal sealed class AgentHooksModule : IDisposable
{
    /// <summary>模块总开关：缺省开启；<c>hub_hooks_enabled=false</c> 时不启动任何 Provider。</summary>
    public const string EnabledKey = "hub_hooks_enabled";

    private readonly PluginContext _context;
    private readonly List<HookProviderBase> _providers = new();
    private readonly List<EventHandler<string>> _configHandlers = new();
    private readonly HashSet<string> _registeredSections = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _hookInstalled = new(StringComparer.OrdinalIgnoreCase);

    private IPluginHost? _host;
    private string _ownerName = "";
    private ILocalizer _t = NullLocalizer.Instance;
    private IPluginLogger _log = NullPluginLogger.Instance;

    public AgentHooksModule(PluginContext context) => _context = context;

    /// <summary>模块总开关（实时读取配置）。</summary>
    public bool IsEnabled => !IsFalse(_context.Config.Get(EnabledKey));

    /// <summary>原 AgentHooks 词条本地化器（由 Initialize 注入宿主根本地化器派生）。</summary>
    public ILocalizer Localizer => _t;

    // ──────────────────────────────────────────────
    //  生命周期
    // ──────────────────────────────────────────────

    public void Initialize(IPluginHost host, string ownerName)
    {
        _host = host;
        _ownerName = ownerName;
        // 旧词条前缀保持不变：Localization.AgentHooksPlugin.*
        _t = host.Localizer.For("Localization.AgentHooksPlugin");
        _log = _context.Logger.For("AgentHooks");

        // ── 按 agent-hooks.json（内置默认 + 用户覆盖）注册 Provider ──
        // 身份、识别方式、事件来源、钩子接入事件/路径全部来自目录配置，不在代码里写死。
        var catalog = AgentHookCatalog.Load(message => _log.Info(message));
        foreach (var def in catalog.Agents)
        {
            var provider = CreateProvider(def);
            if (provider != null) RegisterProvider(provider, ownerName);
        }

        // 模块总开关：关闭时停掉全部 Provider，开启时恢复各自 *_enabled 的状态
        EventHandler<string> moduleHandler = (_, key) =>
        {
            if (key != EnabledKey) return;
            if (IsEnabled) StartAllEnabled();
            else StopAll();
        };
        host.ConfigValueChanged += moduleHandler;
        _configHandlers.Add(moduleHandler);

        // 用户填写的「安装位置」等识别配置变更后立刻重新探测（无需再手动刷新）
        EventHandler<string> detectHandler = (_, key) =>
        {
            foreach (var provider in _providers)
            {
                if (provider.DetectConfigKey == key)
                {
                    RefreshDetection();
                    break;
                }
            }
        };
        host.ConfigValueChanged += detectHandler;
        _configHandlers.Add(detectHandler);

        _log.Info($"Agent 活动模块已加载（检测到 {_providers.Count(p => p.IsInstalled)}/{_providers.Count} 个已安装的 Agent，总开关: {(IsEnabled ? "开" : "关")}）");
    }

    /// <summary>按目录定义的 hooks.kind 选对应的行为适配器（适配器只负责「怎么跑」，配置来自目录）。</summary>
    private HookProviderBase? CreateProvider(AgentHookDefinition def)
    {
        switch (def.Hooks.Kind)
        {
            case "reasonix-windows": return new ReasonixHookProvider(def);
            case "claude-settings": return new ClaudeCodeHookProvider(def);
            case "opencode-plugin": return new OpencodeHookProvider(def);
            case "alma-hooks":
            case "alma-ws": return new AlmaHookProvider(def);
            case "dsh-cordis": return new DshHookProvider(def);
            default:
                _log.Warn($"agent-hooks.json: 不支持的 hooks.kind \"{def.Hooks.Kind}\"（{def.Id}），已跳过");
                return null;
        }
    }

    /// <summary>注册一个 Provider：挂单 Provider 开关监听；已安装的注册配置分区并启动，未安装的仅待命。</summary>
    private void RegisterProvider(HookProviderBase provider, string ownerName)
    {
        provider.SetLocalizer(_t);
        provider.SetDispatcher(_context.Dispatcher);
        provider.SetConfigReader(_context.Config.Get);
        _providers.Add(provider);

        var host = _host;
        if (host == null) return;

        // 配置分区始终注册（未安装的 Agent 也要能在设置里填「安装位置」来做识别）
        RegisterConfigIfNeeded(host, provider, ownerName);

        // 保存委托引用，清理时反注册，避免把插件实例永远挂在宿主事件上
        EventHandler<string> handler = (_, key) =>
        {
            if (key != $"{provider.ConfigPrefix}_enabled") return;

            var currentHost = _host;
            if (currentHost == null || !IsEnabled || !provider.IsInstalled) return;

            if (currentHost.GetConfig(key) != "false")
                provider.Start(currentHost, _context.Scheduler);
            else
                provider.Stop();
        };
        host.ConfigValueChanged += handler;
        _configHandlers.Add(handler);

        if (!provider.IsInstalled)
        {
            _log.Info($"未检测到 {provider.Name}（{provider.Id}），暂不启动");
            return;
        }

        EnsureProviderHooks(provider);

        if (IsEnabled && host.GetConfig($"{provider.ConfigPrefix}_enabled") != "false")
            provider.Start(host, _context.Scheduler);
    }

    /// <summary>已安装的 Agent 自动接入钩子（即使监测开关关着也先把钩子准备好）。</summary>
    private void EnsureProviderHooks(HookProviderBase provider)
    {
        if (!_hookInstalled.Add(provider.Id)) return;

        try
        {
            var message = provider.EnsureHookInstalled();
            if (!string.IsNullOrEmpty(message))
                _log.Info($"[{provider.Id}] {message}");
        }
        catch (Exception ex)
        {
            _log.Warn($"[{provider.Id}] 自动接入钩子失败: {ex.Message}");
        }
    }

    private void RegisterConfigIfNeeded(IPluginHost host, HookProviderBase provider, string ownerName)
    {
        if (!_registeredSections.Add(provider.Id)) return;
        host.RegisterConfig(provider.ConfigSection, ownerName);
    }

    /// <summary>
    /// 重新探测各 Agent 是否已安装（PATH 查询，开销很小）：
    /// 新装的补注册配置并按开关启动；卸载中的停掉并从概览移除。页面打开与点刷新时调用，无需重启应用。
    /// </summary>
    public bool RefreshDetection()
    {
        var host = _host;
        if (host == null) return false;

        var changed = false;
        foreach (var provider in _providers)
        {
            if (provider.IsInstalled)
            {
                RegisterConfigIfNeeded(host, provider, _ownerName);
                EnsureProviderHooks(provider);

                if (IsEnabled && !provider.IsRunning
                    && host.GetConfig($"{provider.ConfigPrefix}_enabled") != "false")
                {
                    provider.Start(host, _context.Scheduler);
                    changed = true;
                }
            }
            else if (provider.IsRunning)
            {
                provider.Stop();
                changed = true;
            }
        }

        if (changed)
            _log.Info($"Agent 安装状态已更新：{string.Join(" / ", _providers.Where(p => p.IsInstalled).Select(p => p.Id))}");

        return changed;
    }

    private void StartAllEnabled()
    {
        var host = _host;
        if (host == null) return;

        foreach (var provider in _providers)
        {
            if (!provider.IsInstalled || provider.IsRunning) continue;
            if (host.GetConfig($"{provider.ConfigPrefix}_enabled") != "false")
                provider.Start(host, _context.Scheduler);
        }
    }

    private void StopAll()
    {
        foreach (var provider in _providers)
        {
            if (provider.IsRunning) provider.Stop();
        }
    }

    public void Dispose()
    {
        var host = _host;
        if (host != null)
        {
            foreach (var handler in _configHandlers)
                host.ConfigValueChanged -= handler;
        }
        _configHandlers.Clear();

        foreach (var provider in _providers)
            provider.Dispose();
        _providers.Clear();
        _host = null;
    }

    // ──────────────────────────────────────────────
    //  给视图 / 入口用的查询与操作
    // ──────────────────────────────────────────────

    /// <summary>概览页的 Agent 卡片数据（只列出本机仍检测到的 Agent；运行中卸载后下次刷新即消失）。</summary>
    public IReadOnlyList<AgentCardData> LoadCards() =>
        _providers
            .Where(provider => provider.IsInstalled)
            .Select(provider => new AgentCardData(
                provider.Id, provider.Emoji, provider.Name, provider.Description, provider.Status, provider.IsRunning))
            .ToList();

    /// <summary>按 id 启停某个 Provider（沿用各自 *_enabled 配置键）。</summary>
    public void ToggleProviderById(string id)
    {
        var host = _host;
        var provider = _providers.FirstOrDefault(p => p.Id == id);
        if (host == null || provider == null) return;

        if (provider.IsRunning)
        {
            provider.Stop();
            host.SetConfig($"{provider.ConfigPrefix}_enabled", "false");
            host.ShowThought($"⏹️ {provider.Name}", _t.Get("MonitorPaused"));
        }
        else
        {
            host.SetConfig($"{provider.ConfigPrefix}_enabled", "true");
            if (IsEnabled)
            {
                provider.Start(host, _context.Scheduler);
                host.ShowThought($"▶️ {provider.Name}", _t.Get("MonitorStarted"));
            }
        }
    }

    /// <summary>打开某个 Provider 自己的配置分组。</summary>
    public void OpenProviderSettings(string id)
    {
        var provider = _providers.FirstOrDefault(p => p.Id == id);
        if (provider != null) _host?.ShowConfigDialog(provider.ConfigSection.Key);
    }

    /// <summary>供 MCP 工具 <c>get_agent_status</c> 调用的状态摘要（JSON）。</summary>
    public string GetStatusJson()
    {
        var host = _host;
        if (host == null)
        {
            return new JsonObject
            {
                ["ok"] = false,
                ["error"] = "Agent 活动模块尚未初始化",
            }.ToJsonString();
        }

        var agents = new JsonArray();
        foreach (var provider in _providers.Where(item => item.IsInstalled))
        {
            agents.Add(new JsonObject
            {
                ["id"] = provider.Id,
                ["name"] = provider.Name,
                ["emoji"] = provider.Emoji,
                ["enabled"] = host.GetConfig($"{provider.ConfigPrefix}_enabled") != "false",
                ["running"] = provider.IsRunning,
                ["working"] = provider.IsWorking,
                ["status"] = provider.Status,
            });
        }

        return new JsonObject
        {
            ["ok"] = true,
            ["moduleEnabled"] = IsEnabled,
            ["agents"] = agents,
        }.ToJsonString();
    }

    private static bool IsFalse(string? value) =>
        string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
}
