using System.Collections.Concurrent;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.Globalization;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Services.PluginHosting;

namespace yopet.Services;

/// <summary>插件宿主实现 —— 插件通过此对象与主程序交互</summary>
public class PluginHostImpl : IPluginHost,
    IPluginServices, IPluginActionRegistry, IPluginConfigHost,
    IPetSurface, IPluginDialogHost, IPluginSessionHost, IHostSettings,
    IPluginStateResetter
{
    private readonly IConfigService _config;

    /// <summary>插件日志对象（所有日志方法放这里）</summary>
    public IPluginLogger Logger { get; }

    /// <summary>插件本地化对象（所有文本读取放这里）</summary>
    public ILocalizer Localizer { get; }

    /// <summary>全局统一的插件定时任务对象（由构造函数注入）</summary>
    public IPluginScheduler Scheduler { get; }

    /// <summary>
    /// 插件注册状态（动作、配置定义）统一用一把锁保护：
    /// 热重载在后台线程清理/注册，UI 线程随时可能读取快照，对外只暴露数组快照避免并发枚举异常。
    /// </summary>
    private readonly Lock _stateGate = new();
    private readonly List<PetActionConfig> _pluginActions = new();
    private readonly List<FileActionConfig> _fileActions = new();
    private readonly List<PluginConfigSection> _pluginConfigs = new();

    /// <summary>插件注册的动作（右键菜单）快照</summary>
    public IReadOnlyList<PetActionConfig> PluginActions
    {
        get { lock (_stateGate) return _pluginActions.ToArray(); }
    }

    /// <summary>插件注册的文件动作（径向菜单）快照</summary>
    public IReadOnlyList<FileActionConfig> FileActions
    {
        get { lock (_stateGate) return _fileActions.ToArray(); }
    }

    /// <summary>当前被激活的默认文件操作（激活后拖文件直接执行，不弹菜单）</summary>
    public FileActionConfig? ActivatedAction { get; set; }

    /// <summary>会话生命周期事件</summary>
    public Action<ISession>? OnSessionStarted { get; set; }
    public Action? OnSessionEnded { get; set; }

    /// <summary>当前活跃会话（无则为 null）</summary>
    public ISession? CurrentSession => _currentSession;

    /// <summary>插件注册的配置定义（只读快照，供统一设置页使用）</summary>
    public IReadOnlyList<PluginConfigSection> PluginConfigSections
    {
        get { lock (_stateGate) return _pluginConfigs.ToArray(); }
    }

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
    public Action<PetAnimation>? OnStartAnimation { get; set; }
    public Action? OnStopAnimation { get; set; }

    /// <summary>任务状态回调</summary>
    public Action<bool>? OnTaskRunningChanged { get; set; }

    private CancellationTokenSource? _currentCts;
    private SessionImpl? _currentSession;
    private volatile bool _isTaskRunning;

    /// <summary>任务从"运行中"变为"空闲"时完成，供气泡队列等待，避免轮询。</summary>
    private readonly Lock _taskGate = new();
    private TaskCompletionSource? _idleSignal;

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

    /// <summary>插件事件池 —— 悬浮提示等常用事件统一注册与管理（含冲突检测、优先级）</summary>
    public PluginEventPool Events { get; } = new();

    /// <summary>插件间能力注册表（只传能力，不传凭据）。</summary>
    public IPluginServiceRegistry Services { get; } = new PluginServiceRegistry();

    public PluginHostImpl(
        IConfigService config,
        IPluginScheduler scheduler,
        IPluginLogger logger,
        ILocalizer localizer,
        IEventBus bus,
        PluginLoader pluginLoader)
    {
        _config = config;
        Scheduler = scheduler;
        Logger = logger;
        Localizer = localizer;
        Bus = bus;
        _pluginLoader = pluginLoader;
    }

    /// <summary>强类型事件总线（根视图；插件拿到的是带作用域的包装）。</summary>
    public IEventBus Bus { get; }

    // ── 文件拖放管线（CoR） ──

    private readonly List<IFileDropHandler> _fileHandlers = [];

    /// <summary>已注册的文件处理器快照（按优先级降序）。</summary>
    public IReadOnlyList<IFileDropHandler> FileHandlers
    {
        get
        {
            lock (_fileHandlers)
                return _fileHandlers.OrderByDescending(h => h.Priority).ToArray();
        }
    }

    public void RegisterFileHandler(IFileDropHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_fileHandlers)
        {
            _fileHandlers.Remove(handler);
            _fileHandlers.Add(handler);
        }
    }

    /// <summary>
    /// 运行文件处理管线：按优先级依次执行认领的处理器，直到有处理器置 Handled。
    /// </summary>
    /// <returns>true=已被处理（调用方不要再弹径向菜单）</returns>
    public async Task<bool> RunFileHandlersAsync(
        IReadOnlyList<string> paths, ItemType itemType, CancellationToken cancellationToken = default)
    {
        if (paths.Count == 0) return false;

        IFileDropHandler[] candidates;
        lock (_fileHandlers)
        {
            candidates = _fileHandlers.Count == 0 ? [] : [.. _fileHandlers];
        }
        if (candidates.Length == 0) return false;

        var context = new FileDropContext(paths, itemType);

        foreach (var handler in candidates.OrderByDescending(h => h.Priority))
        {
            bool claimed;
            try { claimed = handler.CanHandle(context); }
            catch (Exception ex)
            {
                Logger.Error($"文件处理器判定失败 [{handler.GetType().Name}]", ex);
                continue;
            }
            if (!claimed) continue;

            try
            {
                await handler.HandleAsync(context, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Logger.Error($"文件处理器执行失败 [{handler.GetType().Name}]", ex);
                continue;
            }

            if (context.Handled)
            {
                if (!string.IsNullOrWhiteSpace(context.Result))
                    ShowThought("📂", context.Result!);
                Bus.Publish(new FilesDroppedEvent(paths, true));
                return true;
            }
        }

        return context.Handled;
    }

    // ── 消息队列 ──

    /// <summary>
    /// 气泡消息队列 —— 用 <see cref="Channel{T}"/> 代替「ConcurrentQueue + Task.Delay 忙等」：
    /// 入队无锁开销，消费端 <c>ReadAllAsync</c> 真正挂起（无任务时不占 CPU）。
    /// </summary>
    private readonly Channel<ThoughtMessage> _thoughtQueue =
        Channel.CreateUnbounded<ThoughtMessage>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

    private readonly Lock _queueGate = new();
    private Task? _queueConsumer;

    public void EnqueueThought(ThoughtMessage message)
    {
        if (!_thoughtQueue.Writer.TryWrite(message)) return;

        lock (_queueGate)
        {
            if (_queueConsumer is null or { IsCompleted: true })
                _queueConsumer = ConsumeQueueAsync();
        }
    }

    public void ClearThoughtQueue()
    {
        while (_thoughtQueue.Reader.TryRead(out _)) { }
    }

    private async Task ConsumeQueueAsync()
    {
        try
        {
            await foreach (var msg in _thoughtQueue.Reader.ReadAllAsync())
            {
                // 有长任务在跑时让路：等任务结束（由 RunWithAnimation 唤醒），不再 500ms 轮询
                await WaitForIdleAsync().ConfigureAwait(false);

                try
                {
                    OnShowQueuedThought?.Invoke(msg.Title, msg.Text);
                    await Task.Delay(msg.DurationMs).ConfigureAwait(false);
                }
                catch { /* 单条消息失败不影响后续 */ }
                finally
                {
                    // 每条消息到时后都要收起气泡；之前只在队列循环结束后才隐藏，
                    // 而队列永远不会 Complete，导致最后一条消息一直挂在屏幕上不消失。
                    OnHideThought?.Invoke();
                }
            }
        }
        catch { /* 消费者崩溃时静默恢复：下一次入队会重新拉起 */ }
    }

    public void RegisterAction(PluginAction action)
    {
        if (action.Target == ActionTarget.ContextMenu)
        {
            // 右键菜单
            var config = new PetActionConfig
            {
                Name = action.Name,
                Emoji = action.Emoji,
                Reaction = action.Emoji,
                Description = action.Description,
                Group = action.Group,
                Display = action.Display,
                ActionCallback = action.Callback,
            };
            lock (_stateGate) _pluginActions.Add(config);
        }
        else
        {
            // 径向菜单（文件拖放）
            var config = new FileActionConfig
            {
                Name = action.Name,
                Emoji = action.Emoji,
                Description = action.Description,
                FileExtensions = action.FileExtensions,
                AcceptType = action.AcceptType,
                ActionCallback = action.FileCallback,
            };
            lock (_stateGate) _fileActions.Add(config);
        }
    }

    public void UpdateActionName(string currentName, string newName)
    {
        lock (_stateGate)
        {
            var action = _pluginActions.FirstOrDefault(a => a.Name == currentName);
            if (action != null)
                action.Name = newName;
        }
    }

    // ── 会话管理 ──

    public ISession StartSession(string title)
    {
        // 如有现有会话，先结束
        _currentSession?.Cancel();

        var session = new SessionImpl(title);
        session.OnEndRequested = OnSessionEnd;

        _currentSession = session;

        // 自动激活同名的文件动作
        FileActionConfig? match;
        lock (_stateGate)
        {
            match = _fileActions.FirstOrDefault(a =>
                a.Name.Equals(title, StringComparison.OrdinalIgnoreCase));
        }
        if (match != null)
            ActivatedAction = match;

        OnSessionStarted?.Invoke(session);
        // 不设置 IsTaskRunning —— 进度环由 RunWithAnimation 控制
        return session;
    }

    private void OnSessionEnd()
    {
        ActivatedAction = null;
        _currentSession = null;
        // 不重置 IsTaskRunning —— 由 RunWithAnimation 的 finally 块负责
        OnSessionEnded?.Invoke();
    }

    // ── 插件配置 ──

    public void RegisterConfig(PluginConfigSection config, string? pluginName)
    {
        if (!string.IsNullOrWhiteSpace(pluginName))
            config.PluginName = pluginName;

        // 替换同一 Key 的已有配置（插件热加载场景）；无 Key 时回退到标题匹配
        lock (_stateGate)
        {
            _pluginConfigs.RemoveAll(c => !string.IsNullOrWhiteSpace(config.Key)
                ? string.Equals(c.Key, config.Key, StringComparison.OrdinalIgnoreCase)
                : c.Title == config.Title);
            _pluginConfigs.Add(config);
        }
    }

    public void ShowConfigDialog(string configKey)
    {
        // 优先按稳定 Key 匹配，其次按 Title 匹配（兼容旧写法）
        PluginConfigSection? section;
        lock (_stateGate)
        {
            section = _pluginConfigs.FirstOrDefault(s => s.Key == configKey)
                      ?? _pluginConfigs.FirstOrDefault(s => s.Title == configKey);
        }
        if (section != null && OnShowPluginConfig != null)
            _ = OnShowPluginConfig(section);
    }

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

    public void ShowThought(string title, string text)
    {
        OnShowThought?.Invoke(title, text);
    }

    public void ShowReaction(string emoji, PetAnimation animation = PetAnimation.Wave)
    {
        OnStartAnimation?.Invoke(animation);
        OnShowReaction?.Invoke(emoji);
    }

    public void StartAnimation(PetAnimation animation)
    {
        OnStartAnimation?.Invoke(animation);
    }

    public void StopAnimation()
    {
        OnStopAnimation?.Invoke();
    }

    public async Task RunWithAnimation(PetAnimation animation, Func<CancellationToken, Task> action)
    {
        await RunWithAnimation(new[] { animation }, action);
    }

    public async Task RunWithAnimation(IEnumerable<PetAnimation> animations, Func<CancellationToken, Task> action)
    {
        var animList = animations as IReadOnlyList<PetAnimation> ?? animations.ToList();
        if (animList.Count == 0) return;

        var cts = new CancellationTokenSource();
        var idleSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_taskGate)
        {
            // 新任务取代旧任务（重入安全：旧 CTS 只取消，不在这里释放）
            _currentCts?.Cancel();
            _currentCts = cts;
            _idleSignal = idleSignal;
            _isTaskRunning = true;
        }
        OnTaskRunningChanged?.Invoke(true);

        // 动画轮换循环（取消后自然结束，由 finally 等待收敛）
        var animationLoop = RotateAnimationsAsync(animList, cts.Token);

        try { await action(cts.Token).ConfigureAwait(false); }
        finally
        {
            var isOwner = false;
            lock (_taskGate)
            {
                if (ReferenceEquals(_currentCts, cts))
                {
                    _currentCts = null;
                    _isTaskRunning = false;
                    isOwner = true;
                }
                if (ReferenceEquals(_idleSignal, idleSignal))
                    _idleSignal = null;
            }

            cts.Cancel();
            try { await animationLoop.ConfigureAwait(false); } catch { }
            cts.Dispose();

            if (isOwner)
            {
                OnStopAnimation?.Invoke();
                OnTaskRunningChanged?.Invoke(false);
            }
            idleSignal.TrySetResult();
        }
    }

    private async Task RotateAnimationsAsync(IReadOnlyList<PetAnimation> animations, CancellationToken token)
    {
        var idx = 0;
        while (!token.IsCancellationRequested)
        {
            OnStartAnimation?.Invoke(animations[idx % animations.Count]);
            idx++;
            try { await Task.Delay(2000, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>等待"当前无长任务"，由 <see cref="RunWithAnimation"/> 结束时唤醒。</summary>
    private Task WaitForIdleAsync()
    {
        lock (_taskGate)
        {
            if (!_isTaskRunning) return Task.CompletedTask;
            return _idleSignal?.Task ?? Task.CompletedTask;
        }
    }

    public void CancelCurrentTask()
    {
        CancellationTokenSource? cts;
        lock (_taskGate) cts = _currentCts;
        cts?.Cancel();
    }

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

    public string? GetConfig(string key) => _config.GetPluginValue(key);
    public void SetConfig(string key, string value) { _config.SetPluginValue(key, value); }

    public void SaveConfigValues(IReadOnlyDictionary<string, string?> values)
    {
        SavePluginConfig(values.ToDictionary(kv => kv.Key, kv => kv.Value));
    }

    // ── 宿主设置（供设置类插件使用） ──

    private readonly PluginLoader? _pluginLoader;

    public double GetAnimationSpeedMs() => _config.Config.AnimFrameDurationMs;

    public void SetAnimationSpeedMs(double ms)
    {
        _config.Config.AnimFrameDurationMs = Math.Clamp(ms, 30, 300);
        _config.Save();
        PetEvents.NotifyConfigSaved();
    }

    public bool GetDarkTheme() => _config.Config.IsDarkTheme;

    public void SetDarkTheme(bool isDark)
    {
        _config.Config.IsDarkTheme = isDark;
        _config.Save();
        PetEvents.NotifyThemeChanged(isDark);
    }

    public string GetLanguage() => _config.Config.Language;

    public void SetLanguage(string cultureName)
    {
        if (string.IsNullOrWhiteSpace(cultureName)) return;
        _config.Config.Language = cultureName;
        _config.Save();
        try
        {
            Localizer.SetCulture(cultureName);
            LanguageChanged?.Invoke(this, cultureName);
        }
        catch (CultureNotFoundException)
        {
            // 无效文化名:保留配置,但不切换
        }
    }

    public string GetFontFamily() => _config.Config.FontFamily;

    public void SetFontFamily(string fontFamily)
    {
        var value = (fontFamily ?? "").Trim();
        _config.Config.FontFamily = value;
        _config.Save();
        ApplyFontFamily(value);
    }

    private static void ApplyFontFamily(string fontFamily)
    {
        if (Application.Current is not { } app) return;

        // 空值恢复默认字体（Inter 由 WithInterFont 注册）
        app.Resources["AppFontFamily"] = new FontFamily(
            string.IsNullOrWhiteSpace(fontFamily) ? "Inter" : fontFamily);
    }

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

    // ── 热重载 ──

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
        lock (_stateGate)
        {
            _pluginActions.Clear();
            _fileActions.Clear();
            _pluginConfigs.Clear();
        }
        lock (_fileHandlers) _fileHandlers.Clear();
        ActivatedAction = null;
        _currentSession?.Cancel();
    }
}
