using yopet.Core.Models;
using yopet.Sdk;

namespace AgentHooksPlugin;

/// <summary>
/// Agent Hooks 监测插件 —— 统一管理所有 AI 助手（Reasonix、Claude Code 等）的 Hooks 监测。
/// 每种助手由独立的 HookProvider 实现，可在设置列表中查看和编辑配置。
/// </summary>
[Plugin("Agent 钩子", Version = "1.2.0",
    Description = "统一管理所有 AI 助手的活动监测：Reasonix、Claude Code、opencode、Alma 桌面助手",
    SupportedPlatforms = PluginPlatforms.Windows,
    Permissions = PluginPermissions.Filesystem | PluginPermissions.Ui)]
public class AgentHooksPlugin : PluginBase
{
    public AgentHooksPlugin(PluginContext context)
        : base(context)
    {
    }

    private readonly List<HookProviderBase> _providers = new();
    private readonly List<EventHandler<string>> _configHandlers = new();
    private IPluginHost? _host;

    public override string Name => T("Name");

    public override async Task InitializeAsync(IPluginHost host)
    {
        _host = host;
        await base.InitializeAsync(host);

        // ── 注册所有 Provider ──
        RegisterProvider(new ReasonixHookProvider());
        RegisterProvider(new ClaudeCodeHookProvider());
        RegisterProvider(new OpencodeHookProvider());
        RegisterProvider(new AlmaHookProvider());

        // ── 右键菜单 ──
        host.RegisterAction(new PluginAction
        {
            Name = T("SettingsAction"),
            Emoji = "👾",
            Description = T("SettingsActionDesc"),
            Group = T("Group"),
            Display = LocalizedDisplay.Of(
                name: () => T("SettingsAction"),
                group: () => T("Group"),
                description: () => T("SettingsActionDesc")),
            Target = ActionTarget.ContextMenu,
            Callback = ShowAgentList,
        });

        Logger.Info($"Agent 钩子插件已加载 ({_providers.Count} 个 Provider)");
    }

    /// <summary>注册一个 Provider，自动配置并启动</summary>
    private void RegisterProvider(HookProviderBase provider)
    {
        provider.SetLocalizer(Localizer);
        provider.SetDispatcher(Dispatcher);
        _providers.Add(provider);

        // 注册配置定义
        if (_host != null)
        {
            _host.RegisterConfig(provider.ConfigSection, Name);

            // 启动该 Provider
            if (_host.GetConfig($"{provider.ConfigPrefix}_enabled") != "false")
                provider.Start(_host, Scheduler);

            // 监听该 Provider 的配置启用/关闭（保存委托引用，清理时反注册，避免把插件实例永远挂在宿主事件上）
            EventHandler<string> handler = (_, key) =>
            {
                if (key != $"{provider.ConfigPrefix}_enabled") return;

                var host = _host;
                if (host == null) return;

                if (host.GetConfig(key) != "false")
                    provider.Start(host, Scheduler);
                else
                    provider.Stop();
            };
            _host.ConfigValueChanged += handler;
            _configHandlers.Add(handler);
        }
    }

    /// <summary>打开看板：每个 Agent 一张小卡片，可启停、可进各自设置。</summary>
    private async Task ShowAgentList()
    {
        if (_host == null) return;

        var view = new Views.AgentHooksView(
            load: () => _providers.Select(p => new Views.AgentCardData(
                p.Id, p.Emoji, p.Name, p.Description, p.Status, p.IsRunning)).ToList(),
            toggle: ToggleProviderById,
            openProviderSettings: OpenProviderSettings,
            localize: T);

        await _host.ShowCustomViewAsync(view, T("ListTitle"));
    }

    /// <summary>按 id 启停某个 Provider。</summary>
    private void ToggleProviderById(string id)
    {
        var provider = _providers.FirstOrDefault(p => p.Id == id);
        if (provider != null) ToggleProvider(provider);
    }

    /// <summary>打开某个 Provider 自己的配置分组。</summary>
    private void OpenProviderSettings(string id)
    {
        var provider = _providers.FirstOrDefault(p => p.Id == id);
        if (provider != null) _host?.ShowConfigDialog(provider.ConfigSection.Key);
    }

    /// <summary>切换单个 Provider 的启停状态</summary>
    private void ToggleProvider(HookProviderBase provider)
    {
        if (_host == null) return;

        if (provider.IsRunning)
        {
            provider.Stop();
            _host.SetConfig($"{provider.ConfigPrefix}_enabled", "false");
            _host.ShowThought($"⏹️ {provider.Name}", T("MonitorPaused"));
        }
        else
        {
            _host.SetConfig($"{provider.ConfigPrefix}_enabled", "true");
            provider.Start(_host, Scheduler);
            _host.ShowThought($"▶️ {provider.Name}", T("MonitorStarted"));
        }
    }

    public override Task CleanupAsync()
    {
        if (_host != null)
        {
            foreach (var handler in _configHandlers)
                _host.ConfigValueChanged -= handler;
        }
        _configHandlers.Clear();

        foreach (var p in _providers)
            p.Dispose();
        _providers.Clear();
        return base.CleanupAsync();
    }
}
