using System.Text.Json;
using yopet.Services.DependencyInjection;
using Avalonia.Controls;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Services.PluginHosting;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 插件宿主实现 —— 插件通过此对象与主程序交互。
/// 本类只做门面与 UI 回调接线，状态/队列/会话/设置分别由 <see cref="PluginHosting"/> 下的协作者承载。
/// </summary>
[AutoRegister]
public class PluginHostImpl : IPluginHost, IPluginCatalog,
    IPluginServices, IPluginActionRegistry, IPluginConfigHost,
    IPetSurface, IPluginDialogHost, IPluginSessionHost, IHostSettings,
    IPluginStateResetter
{
    private readonly IConfigService _config;
    private readonly PluginLoader? _pluginLoader;
    private readonly HostActionStore _actions = new();
    private readonly HostFileDropPipeline _fileDrop;
    private readonly HostThoughtQueue _thoughts;
    private readonly HostTaskRunner _tasks = new();
    private readonly HostSessionManager _sessions;
    private readonly HostSettingsService _settings;
    private readonly IDispatcherService _dispatcher;

    public PluginHostImpl(
        IConfigService config,
        IPluginScheduler scheduler,
        IPluginLogger logger,
        ILocalizer localizer,
        IEventBus bus,
        PluginLoader pluginLoader,
        IDispatcherService? dispatcher = null)
    {
        _config = config;
        Scheduler = scheduler;
        Logger = logger;
        Localizer = localizer;
        Bus = bus;
        _pluginLoader = pluginLoader;
        _dispatcher = dispatcher ?? NullDispatcherService.Instance;

        _sessions = new HostSessionManager(_actions);
        _fileDrop = new HostFileDropPipeline(logger, ShowThought, bus);
        _thoughts = new HostThoughtQueue(
            waitForIdle: () => _tasks.WaitForIdleAsync(),
            show: (title, text) => OnShowQueuedThought?.Invoke(title, text),
            hide: () => OnHideThought?.Invoke());
        _settings = new HostSettingsService(config, localizer, OnLanguageApplied, OnFontFamilyApplied);
    }

    /// <summary>插件日志对象（所有日志方法放这里）</summary>
    public IPluginLogger Logger { get; }

    /// <summary>插件本地化对象（所有文本读取放这里）</summary>
    public ILocalizer Localizer { get; }

    /// <summary>全局统一的插件定时任务对象（由构造函数注入）</summary>
    public IPluginScheduler Scheduler { get; }

    /// <summary>强类型事件总线（根视图；插件拿到的是带作用域的包装）。</summary>
    public IEventBus Bus { get; }

    /// <summary>插件事件池 —— 悬浮提示等常用事件统一注册与管理（含冲突检测、优先级）</summary>
    public PluginEventPool Events { get; } = new();

    /// <summary>插件间能力注册表（只传能力，不传凭据）。</summary>
    public IPluginServiceRegistry Services { get; } = new PluginServiceRegistry();

    // ── 注册状态（动作 / 配置） ──

    /// <summary>插件注册的动作（右键菜单）快照</summary>
    public IReadOnlyList<PetActionConfig> PluginActions => _actions.Actions;

    /// <summary>插件注册的文件动作（径向菜单）快照</summary>
    public IReadOnlyList<FileActionConfig> FileActions => _actions.FileActions;

    /// <summary>当前被激活的默认文件操作（激活后拖文件直接执行，不弹菜单）</summary>
    public FileActionConfig? ActivatedAction
    {
        get => _actions.ActivatedAction;
        set => _actions.ActivatedAction = value;
    }

    /// <summary>插件注册的配置定义（只读快照，供统一设置页使用）</summary>
    public IReadOnlyList<PluginConfigSection> PluginConfigSections => _actions.ConfigSections;

    public void RegisterAction(PluginAction action) => _actions.Register(action);

    public void UpdateActionName(string currentName, string newName) =>
        _actions.UpdateActionName(currentName, newName);

    public void RegisterConfig(PluginConfigSection config, string? pluginName = null) =>
        _actions.RegisterConfig(config, pluginName);

    public void ShowConfigDialog(string configKey)
    {
        var section = _actions.FindConfig(configKey);
        if (section != null && OnShowPluginConfig != null)
            _ = OnShowPluginConfig(section);
    }

    // ── 会话生命周期 ──

    /// <summary>会话生命周期事件</summary>
    public Action<ISession>? OnSessionStarted
    {
        get => _sessions.Started;
        set => _sessions.Started = value;
    }

    public Action? OnSessionEnded
    {
        get => _sessions.Ended;
        set => _sessions.Ended = value;
    }

    /// <summary>当前活跃会话（无则为 null）</summary>
    public ISession? CurrentSession => _sessions.Current;

    public ISession StartSession(string title) => _sessions.Start(title);

    // ── 事件 / UI 回调 ──

    /// <summary>配置变更事件</summary>
    public event EventHandler<string>? ConfigValueChanged;

    /// <summary>语言切换成功后触发，供插件刷新本地化文本。</summary>
    public event EventHandler<string>? LanguageChanged;

    /// <summary>打开插件配置弹窗的回调（由 UI 层设置）</summary>
    public Func<PluginConfigSection, Task>? OnShowPluginConfig { get; set; }

    /// <summary>显示气泡文字的 UI 回调</summary>
    public Action<string, string>? OnShowThought { get; set; }

    /// <summary>队列消息展示回调（由 Queue 消费者调用；每条消息展示 DurationMs 后会触发 <see cref="OnHideThought"/>）</summary>
    public Action<string, string>? OnShowQueuedThought { get; set; }

    /// <summary>隐藏气泡回调</summary>
    public Action? OnHideThought { get; set; }

    /// <summary>显示反应 emoji 的回调</summary>
    public Action<string>? OnShowReaction { get; set; }

    /// <summary>动画控制回调</summary>
    public Action<PetAnimation>? OnStartAnimation
    {
        get => _tasks.AnimationRequested;
        set => _tasks.AnimationRequested = value;
    }

    public Action? OnStopAnimation
    {
        get => _tasks.AnimationStopped;
        set => _tasks.AnimationStopped = value;
    }

    /// <summary>任务状态回调</summary>
    public Action<bool>? OnTaskRunningChanged
    {
        get => _tasks.TaskRunningChanged;
        set => _tasks.TaskRunningChanged = value;
    }

    /// <summary>运行时字体应用回调（由 App 层设置；空字符串表示恢复默认字体）</summary>
    public Action<string>? OnApplyFontFamily { get; set; }

    /// <summary>输入框回调</summary>
    public Func<string, string, string?, Task<string?>>? OnShowInputDialog { get; set; }

    /// <summary>确认框回调</summary>
    public Func<string, string, Task<bool>>? OnShowConfirmDialog { get; set; }

    /// <summary>选项/输入对话框回调</summary>
    public Func<PromptDialogConfig, Task<IReadOnlyList<string>?>>? OnShowPromptDialog { get; set; }

    public Func<IDialogView, Action>? OnShowDialog { get; set; }

    /// <summary>列表弹窗回调</summary>
    public Func<ListDialogConfig, Task>? OnShowListDialog { get; set; }

    /// <summary>显示插件自定义页面的 UI 回调（由 App 层设置，传入已实例化的 Control）</summary>
    public Func<Control, string?, Task>? OnShowCustomView { get; set; }

    private void OnLanguageApplied(string cultureName) => LanguageChanged?.Invoke(this, cultureName);

    private void OnFontFamilyApplied(string fontFamily) => OnApplyFontFamily?.Invoke(fontFamily);

    // ── 文件拖放管线（CoR） ──

    /// <summary>已注册的文件处理器快照（按优先级降序）。</summary>
    public IReadOnlyList<IFileDropHandler> FileHandlers => _fileDrop.Handlers;

    public void RegisterFileHandler(IFileDropHandler handler) => _fileDrop.Register(handler);

    /// <summary>
    /// 运行文件处理管线：按优先级依次执行认领的处理器，直到有处理器置 Handled。
    /// </summary>
    /// <returns>true=已被处理（调用方不要再弹径向菜单）</returns>
    public Task<bool> RunFileHandlersAsync(
        IReadOnlyList<string> paths, ItemType itemType, CancellationToken cancellationToken = default) =>
        _fileDrop.RunAsync(paths, itemType, cancellationToken);

    // ── 气泡消息队列 ──

    public void EnqueueThought(ThoughtMessage message) => _thoughts.Enqueue(message);

    public void ClearThoughtQueue() => _thoughts.Clear();

    // ── 插件配置保存 ──

    /// <summary>
    /// 批量保存插件配置值并通知插件。
    /// 由 PluginConfigDialog 保存后调用。
    /// </summary>
    public void SavePluginConfig(Dictionary<string, string?> values)
    {
        _config.SetPluginValuesBatch(values);
        foreach (var key in values.Keys)
            ConfigValueChanged?.Invoke(this, key);
    }

    public string? GetConfig(string key) => _config.GetPluginValue(key);

    public void SetConfig(string key, string value) => _config.SetPluginValue(key, value);

    public void SaveConfigValues(IReadOnlyDictionary<string, string?> values) =>
        SavePluginConfig(values.ToDictionary(kv => kv.Key, kv => kv.Value));

    // ── 宠物表现 ──

    public void ShowThought(string title, string text)
    {
        OnShowThought?.Invoke(title, text);
    }

    public void ShowReaction(string emoji, PetAnimation animation = PetAnimation.Wave)
    {
        _tasks.StartAnimation(animation);
        OnShowReaction?.Invoke(emoji);
    }

    public void StartAnimation(PetAnimation animation) => _tasks.StartAnimation(animation);

    public void StopAnimation() => _tasks.StopAnimation();

    public Task RunWithAnimation(PetAnimation animation, Func<CancellationToken, Task> action) =>
        _tasks.RunWithAnimation(animation, action);

    public Task RunWithAnimation(IEnumerable<PetAnimation> animations, Func<CancellationToken, Task> action) =>
        _tasks.RunWithAnimation(animations, action);

    public void CancelCurrentTask() => _tasks.Cancel();

    // ── 对话框 ──

    public Task<string?> ShowInputDialog(string title, string placeholder, string? initialValue = null)
    {
        if (OnShowInputDialog != null)
            return OnShowInputDialog(title, placeholder, initialValue);
        return Task.FromResult<string?>(null);
    }

    public Task<bool> ShowConfirmDialog(string title, string text)
    {
        if (OnShowConfirmDialog != null)
            return OnShowConfirmDialog(title, text);
        return Task.FromResult(false);
    }

    public Task<IReadOnlyList<string>?> ShowPromptDialog(PromptDialogConfig config)
    {
        if (OnShowPromptDialog != null)
            return OnShowPromptDialog(config);
        return Task.FromResult<IReadOnlyList<string>?>(null);
    }

    public async Task<T?> ShowDialogAsync<T>(IDialogView<T> dialog)
    {
        if (OnShowDialog == null)
            return default;

        Action? close = null;
        try
        {
            close = OnShowDialog(dialog);
            return await dialog.Result;
        }
        finally
        {
            close?.Invoke();
        }
    }

    public Task ShowListDialog(ListDialogConfig config)
    {
        if (OnShowListDialog != null)
            return OnShowListDialog(config);
        return Task.CompletedTask;
    }

    public Task ShowCustomViewAsync(Control view, string? title = null)
    {
        if (OnShowCustomView != null)
            return OnShowCustomView(view, title);
        return Task.CompletedTask;
    }

    // ── 宿主设置（供设置类插件使用） ──

    public double GetAnimationSpeedMs() => _settings.AnimationSpeedMs;

    public void SetAnimationSpeedMs(double ms) => _settings.SetAnimationSpeedMs(ms);

    public bool GetDarkTheme() => _settings.DarkTheme;

    public void SetDarkTheme(bool isDark) => _settings.SetDarkTheme(isDark);

    public string GetLanguage() => _settings.Language;

    public void SetLanguage(string cultureName) => _settings.SetLanguage(cultureName);

    public string GetFontFamily() => _settings.FontFamily;

    public void SetFontFamily(string fontFamily) => _settings.SetFontFamily(fontFamily);

    // ── 插件清单与热重载 ──

    public IReadOnlyList<PluginInfo> LoadedPlugins =>
        _pluginLoader?.LoadedPlugins.Select(p => new PluginInfo
        {
            Name = p.Name,
            Version = p.Version,
            Description = p.Description,
            LoadMs = p.LoadMs,
            InitMs = p.InitMs,
            Error = p.Error,
            Permissions = (int)p.Permissions,
            PermissionsText = FormatPermissions(p.Permissions),
            UndeclaredPermissions = (int)p.UndeclaredPermissions,
            UndeclaredPermissionsText = FormatPermissions(p.UndeclaredPermissions),
        })
        .Concat(_pluginLoader?.RejectedPlugins.Select(r => new PluginInfo
        {
            Name = r.Name,
            Error = $"未加载：{r.Reason}",
        }) ?? [])
        .ToList() ?? new List<PluginInfo>();

    /// <summary>把权限位格式化成 "Filesystem, Network" 这样的文本（None 返回空串）。</summary>
    public static string FormatPermissions(PluginPermissions permissions) =>
        permissions == PluginPermissions.None ? "" : permissions.ToString();

    // ── 统一插件目录与 Action 调用（IPluginCatalog） ──

    public IReadOnlyList<PluginDescriptor> GetPlugins()
    {
        var registered = _actions.RegisteredActions;
        var plugins = new List<PluginDescriptor>();

        foreach (var loaded in _pluginLoader?.LoadedPlugins ?? [])
        {
            try
            {
                var plugin = loaded.Plugin;
                var id = GetPluginId(plugin);
                var actionCount = registered.Count(item =>
                    string.Equals(item.OwnerAssembly, id, StringComparison.OrdinalIgnoreCase));
                plugins.Add(new PluginDescriptor(
                    id, plugin.Name, plugin.Version, plugin.Description,
                    loaded.Error is null, loaded.Error, actionCount));
            }
            catch
            {
                // 卸载过程中的插件不再可访问
            }
        }

        if (_pluginLoader is { } loader)
        {
            foreach (var rejected in loader.RejectedPlugins)
            {
                plugins.Add(new PluginDescriptor(
                    "rejected:" + rejected.Name, rejected.Name, "", "",
                    false, $"未加载：{rejected.Reason}", 0));
            }
        }

        return plugins;
    }

    public IReadOnlyList<PluginActionDescriptor> GetActions(string? plugin = null)
    {
        var registered = _actions.RegisteredActions;
        if (registered.Count == 0) return [];

        var descriptors = GetPlugins();
        HashSet<string>? allowedIds = null;
        if (!string.IsNullOrWhiteSpace(plugin))
        {
            var query = plugin.Trim();
            var matched = descriptors
                .Where(item => item.Id.Equals(query, StringComparison.OrdinalIgnoreCase)
                               || item.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matched.Count == 0) return [];
            allowedIds = matched.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        var result = new List<PluginActionDescriptor>();
        foreach (var item in registered)
        {
            if (allowedIds != null && !allowedIds.Contains(item.OwnerAssembly))
                continue;

            var ownerName = descriptors
                .FirstOrDefault(descriptor =>
                    descriptor.Id.Equals(item.OwnerAssembly, StringComparison.OrdinalIgnoreCase))?.Name
                ?? (string.IsNullOrWhiteSpace(item.OwnerAssembly) ? "unknown" : item.OwnerAssembly);

            result.Add(ToActionDescriptor(item, ownerName));
        }

        return result;
    }

    public async Task<PluginActionResult> InvokeActionAsync(
        string action,
        string? plugin = null,
        IReadOnlyDictionary<string, string?>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(action))
            return new PluginActionResult(false, "action 不能为空");

        if (cancellationToken.IsCancellationRequested)
            return new PluginActionResult(false, "已取消");

        var resolved = ResolveRegisteredAction(action.Trim(), plugin);
        if (resolved.Error is not null)
            return new PluginActionResult(false, resolved.Error);

        var registered = resolved.Action!;
        var args = arguments ?? EmptyArguments;

        async Task<PluginActionResult> RunCoreAsync()
        {
            try
            {
                if (registered.Action.InvokeCallback is { } invoke)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var message = await invoke(args);
                    return new PluginActionResult(true,
                        string.IsNullOrWhiteSpace(message) ? $"已调用动作 {registered.Action.Name}" : message);
                }

                if (registered.Action.Target == ActionTarget.RadialMenu
                    && registered.Action.FileCallback is { } fileCallback)
                {
                    var files = ParseFileArguments(args);
                    if (files.Length == 0)
                        return new PluginActionResult(false, "缺少有效参数 files（文件路径列表：换行/分号分隔或 JSON 数组）");

                    await fileCallback(files);
                    return new PluginActionResult(true,
                        $"已调用文件动作 {registered.Action.Name}（{files.Length} 个文件）");
                }

                if (registered.Action.Callback is { } callback)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await callback();
                    return new PluginActionResult(true, $"已调用动作 {registered.Action.Name}");
                }

                return new PluginActionResult(false, $"动作 {registered.Action.Name} 未提供可调用回调");
            }
            catch (OperationCanceledException)
            {
                return new PluginActionResult(false, "已取消");
            }
            catch (Exception ex)
            {
                return new PluginActionResult(false, ex.Message);
            }
        }

        try
        {
            var actionId = ActionId(registered.Action);
            PluginActionResult result;
            if (registered.Action.Target == ActionTarget.Api)
            {
                result = await RunCoreAsync();
            }
            else
            {
                var task = _dispatcher.InvokeAsync(RunCoreAsync);
                result = cancellationToken.CanBeCanceled
                    ? await task.WaitAsync(cancellationToken)
                    : await task;
            }

            Logger.Info($"[插件目录] 调用 {registered.OwnerAssembly}/{actionId} -> "
                        + (result.Ok ? "成功" : $"失败: {result.Message}"));
            return result;
        }
        catch (OperationCanceledException)
        {
            return new PluginActionResult(false, "已取消");
        }
        catch (Exception ex)
        {
            return new PluginActionResult(false, ex.Message);
        }
    }

    private (HostActionStore.RegisteredAction? Action, string? Error) ResolveRegisteredAction(
        string action, string? plugin)
    {
        var registered = _actions.RegisteredActions;
        if (registered.Count == 0)
            return (null, "当前没有插件注册任何 Action");

        var descriptors = GetPlugins();
        HashSet<string>? ownerIds = null;
        if (!string.IsNullOrWhiteSpace(plugin))
        {
            var query = plugin.Trim();
            var matchedPlugins = descriptors
                .Where(item => item.Id.Equals(query, StringComparison.OrdinalIgnoreCase)
                               || item.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matchedPlugins.Count == 0)
            {
                var availablePlugins = string.Join(", ",
                    descriptors.Where(item => item.IsHealthy).Select(item => $"{item.Name}({item.Id})"));
                return (null, $"未找到插件「{query}」。可用插件: {availablePlugins}");
            }

            ownerIds = matchedPlugins.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        var matches = registered
            .Where(item => (ownerIds == null || ownerIds.Contains(item.OwnerAssembly))
                           && ActionMatches(item.Action, action))
            .ToList();

        if (matches.Count == 0)
        {
            var availableActions = string.Join(", ", registered
                .Where(item => ownerIds == null || ownerIds.Contains(item.OwnerAssembly))
                .Select(item => ActionId(item.Action))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(40));
            return (null, $"未找到动作「{action}」"
                          + (string.IsNullOrWhiteSpace(plugin) ? "" : $"（插件 {plugin}）")
                          + $"。可用动作: {availableActions}");
        }

        if (matches.Count > 1)
        {
            var candidates = string.Join(", ", matches.Select(item =>
                $"{item.OwnerAssembly}/{ActionId(item.Action)}"));
            return (null, $"动作「{action}」匹配到多个实现，请指定 plugin: {candidates}");
        }

        return (matches[0], null);
    }

    private static PluginActionDescriptor ToActionDescriptor(
        HostActionStore.RegisteredAction registered, string pluginName)
    {
        var action = registered.Action;
        var parameters = action.Parameters?.ToArray() ?? [];
        if (action.Target == ActionTarget.RadialMenu
            && !parameters.Any(parameter => parameter.Name.Equals("files", StringComparison.OrdinalIgnoreCase)))
        {
            parameters = [.. parameters, new PluginActionParameter(
                "files", "string", "文件路径列表：换行/分号分隔，或 JSON 字符串数组", Required: true)];
        }

        var target = action.Target switch
        {
            ActionTarget.ContextMenu => "context_menu",
            ActionTarget.RadialMenu => "radial_menu",
            ActionTarget.Api => "api",
            _ => action.Target.ToString().ToLowerInvariant(),
        };

        return new PluginActionDescriptor(
            registered.OwnerAssembly,
            pluginName,
            ActionId(action),
            action.Name,
            action.Description,
            target,
            action.Group,
            action.Emoji,
            action.InvokeCallback is not null || parameters.Length > 0,
            parameters);
    }

    private static bool ActionMatches(PluginAction action, string query) =>
        string.Equals(ActionId(action), query, StringComparison.OrdinalIgnoreCase)
        || string.Equals(action.Name, query, StringComparison.OrdinalIgnoreCase);

    private static string ActionId(PluginAction action) =>
        string.IsNullOrWhiteSpace(action.Key) ? action.Name : action.Key;

    private static string GetPluginId(IPlugin plugin) =>
        plugin.GetType().Assembly.GetName().Name ?? plugin.GetType().Name;

    private static string[] ParseFileArguments(IReadOnlyDictionary<string, string?> arguments)
    {
        if (!arguments.TryGetValue("files", out var raw) || string.IsNullOrWhiteSpace(raw))
            return [];

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<string[]>(trimmed);
                if (parsed is not null)
                    return parsed.Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
            }
            catch (JsonException)
            {
                // 不是合法 JSON 数组则退回分隔符解析
            }
        }

        return trimmed.Split(['\n', '\r', ';', '|'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static readonly IReadOnlyDictionary<string, string?> EmptyArguments =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    /// <summary>热重载所有插件：清理→卸载→重新加载→初始化（由主程序 UI 触发）</summary>
    public async Task ReloadAllAsync()
    {
        if (_pluginLoader == null) return;
        await _pluginLoader.ReloadAllAsync(this);
    }

    /// <summary>
    /// 重置插件在宿主上注册的残留状态（热重载前调用），
    /// 避免新旧插件实例的动作、激活态、会话互相串扰。
    /// </summary>
    void IPluginStateResetter.ResetPluginState()
    {
        _actions.Clear();
        _fileDrop.Clear();
        _sessions.CancelCurrent();
    }
}
