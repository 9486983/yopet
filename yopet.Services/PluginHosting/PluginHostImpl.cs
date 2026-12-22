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
    private readonly HostPluginCatalog _catalog;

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
        _catalog = new HostPluginCatalog(
            _actions,
            () => _pluginLoader?.LoadedPlugins ?? [],
            () => _pluginLoader?.RejectedPlugins ?? [],
            logger,
            _dispatcher);

        _sessions = new HostSessionManager(_actions);
        _fileDrop = new HostFileDropPipeline(logger, (title, text) => ShowThought(title, text), bus);
        _thoughts = new HostThoughtQueue(
            waitForIdle: async () =>
            {
                await _tasks.WaitForIdleAsync();
                if (WaitForBubbleSlot != null) await WaitForBubbleSlot();
            },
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

    /// <summary>显示气泡文字的 UI 回调（带插队标记）；未设置时回退到 <see cref="OnShowThought"/></summary>
    public Action<string, string, bool>? OnShowThoughtWithPriority { get; set; }

    /// <summary>显示自定义控件气泡的 UI 回调（content, title, duration）</summary>
    public Action<Control, string?, TimeSpan?>? OnShowBubbleContent { get; set; }

    /// <summary>显示自定义控件气泡的 UI 回调（带插队标记）；未设置时回退到 <see cref="OnShowBubbleContent"/></summary>
    public Action<Control, string?, TimeSpan?, bool>? OnShowBubbleContentWithPriority { get; set; }

    /// <summary>队列消息展示回调（由 Queue 消费者调用；每条消息展示 DurationMs 后会触发 <see cref="OnHideThought"/>）</summary>
    public Action<string, string>? OnShowQueuedThought { get; set; }

    /// <summary>隐藏气泡回调</summary>
    public Action? OnHideThought { get; set; }

    /// <summary>等待气泡槽位空闲（由 UI 桥接设置）；排队消息在展示前等待它完成，避免被自定义气泡盖住。</summary>
    public Func<Task>? WaitForBubbleSlot { get; set; }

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

    public void ShowThought(string title, string text, bool prioritize = false)
    {
        if (OnShowThoughtWithPriority != null)
            OnShowThoughtWithPriority(title, text, prioritize);
        else
            OnShowThought?.Invoke(title, text);
    }

    public void ShowBubbleContent(
        Control content,
        string? title = null,
        TimeSpan? duration = null,
        bool prioritize = false)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (duration is { } wait && wait <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration), "duration 必须大于 0");
        if (OnShowBubbleContentWithPriority != null)
            OnShowBubbleContentWithPriority(content, title, duration, prioritize);
        else
            OnShowBubbleContent?.Invoke(content, title, duration);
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

    // ── 统一插件目录与 Action 调用（委托 HostPluginCatalog） ──

    public IReadOnlyList<PluginDescriptor> GetPlugins() => _catalog.GetPlugins();

    public IReadOnlyList<PluginActionDescriptor> GetActions(string? plugin = null) =>
        _catalog.GetActions(plugin);

    public Task<PluginActionResult> InvokeActionAsync(
        string action,
        string? plugin = null,
        IReadOnlyDictionary<string, string?>? arguments = null,
        CancellationToken cancellationToken = default) =>
        _catalog.InvokeActionAsync(action, plugin, arguments, cancellationToken);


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