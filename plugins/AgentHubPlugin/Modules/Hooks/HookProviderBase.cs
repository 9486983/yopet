using yopet.Core.Interfaces;
using yopet.Sdk;

namespace AgentHooksPlugin;

/// <summary>
/// Agent Hook 提供者基类 —— 每种 AI 助手（Reasonix、Claude Code 等）
/// 继承此类实现自己的事件监听逻辑；身份、识别方式、事件来源与钩子接入配置都来自
/// <see cref="AgentHookDefinition"/>（agent-hooks.json，数据驱动，不在代码里写死）。
/// </summary>
public abstract class HookProviderBase : IDisposable
{
    private ILocalizer? _localizer;
    private IDispatcherService? _dispatcher;
    private Func<string, string?>? _getConfig;

    /// <summary>本 Provider 的目录定义（来自 agent-hooks.json / 内置默认）。</summary>
    protected AgentHookDefinition Def { get; }

    protected HookProviderBase(AgentHookDefinition def) => Def = def;

    /// <summary>由插件在注册 Provider 时注入已绑定前缀的本地化器。</summary>
    internal void SetLocalizer(ILocalizer localizer) => _localizer = localizer;

    /// <summary>由插件在注册 Provider 时注入 UI 线程调度服务（与 Logger/本地化同级能力）。</summary>
    internal void SetDispatcher(IDispatcherService dispatcher) => _dispatcher = dispatcher;

    /// <summary>由模块在注册 Provider 时注入配置读取器（启动前也能读，用于安装位置等探测配置）。</summary>
    internal void SetConfigReader(Func<string, string?> getConfig) => _getConfig = getConfig;

    /// <summary>读取本插件的配置值（未注入时返回 null）。</summary>
    protected string? GetConfig(string key) => _getConfig?.Invoke(key);

    /// <summary>UI 线程调度服务：<c>Post</c> 投递、<c>InvokeAsync</c> 等待。</summary>
    protected IDispatcherService Dispatcher => _dispatcher ?? NullDispatcherService.Instance;

    /// <summary>取当前语言的 Agent Hooks 词条</summary>
    protected string T(string key) => _localizer?.Get(key) ?? key;

    /// <summary>唯一标识（来自目录定义的 id，如 "reasonix"、"claude"）</summary>
    public virtual string Id => Def.Id;

    /// <summary>
    /// 本机是否检测到该 Agent 已安装 —— 按目录定义的 detect（平台 / 命令 / 路径 / 进程 / 用户配置的安装位置）判断。
    /// 未安装的 Provider 不启动、不出现在「Agent 中心」概览里；装好后刷新即可重新探测。
    /// </summary>
    public virtual bool IsInstalled => Def.IsDetected(GetConfig);

    /// <summary>
    /// 影响「是否已安装」判断的配置键（来自目录定义的 detect.configKey）：用户保存该键后模块会立刻重新探测。
    /// </summary>
    public virtual string? DetectConfigKey => Def.Detect.ConfigKey;

    /// <summary>设置页里「安装位置（识别用）」字段：仅当目录定义配置了 detect.configKey 时生成。</summary>
    protected PluginConfigField? BuildInstallPathField()
    {
        var key = Def.Detect.ConfigKey;
        if (string.IsNullOrWhiteSpace(key)) return null;

        return new PluginConfigField
        {
            Key = key,
            Label = T(Def.Detect.ConfigLabelKey),
            Type = PluginConfigFieldType.FilePath,
            Description = T(Def.Detect.ConfigDescriptionKey),
        };
    }

    /// <summary>
    /// 安装/更新本 Agent 的外部钩子接入（识别到已安装时由模块调用，跟监测开关无关；幂等）。
    /// 返回一条日志说明（无改动返回 null）。默认无操作：自动安装放在子类 Start/OnStarted 里。
    /// </summary>
    public virtual string? EnsureHookInstalled() => null;

    /// <summary>显示名称（如 "Reasonix Code"）</summary>
    public virtual string Name => Def.Name;

    /// <summary>Emoji 图标</summary>
    public virtual string Emoji => Def.Emoji;

    /// <summary>简短描述（目录里给的 descriptionKey 走词条，其次 description 字面量）</summary>
    public virtual string Description =>
        !string.IsNullOrWhiteSpace(Def.DescriptionKey) ? T(Def.DescriptionKey)
        : !string.IsNullOrWhiteSpace(Def.Description) ? Def.Description
        : "";

    /// <summary>当前状态（"运行中" / "已暂停" / "未启动"）</summary>
    public virtual string Status => _isRunning ? T("StatusRunning") : T("StatusPaused");

    /// <summary>该 Provider 的配置定义（注册到主程序配置页）</summary>
    public abstract PluginConfigSection ConfigSection { get; }

    /// <summary>配置键名前缀（如 "reasonix_"），用于隔离各 Provider 的配置</summary>
    public virtual string ConfigPrefix => Def.ConfigPrefix;

    /// <summary>是否正在运行</summary>
    public bool IsRunning => _isRunning;
    protected bool _isRunning;

    /// <summary>
    /// 工作状态在无后续事件时的自动恢复时间（毫秒）。
    /// 0 表示关闭自动恢复，完全依赖 session_end / stop 等结束事件。
    /// </summary>
    protected virtual int WorkingIdleTimeoutMs => 0;

    private IPluginHost? _host;
    private IPluginScheduler? _scheduler;

    /// <summary>当前注入的宿主（Provider 停止后为 null）。</summary>
    protected IPluginHost? Host => _host;

    /// <summary>插件级调度器（jobId 已按插件隔离）。</summary>
    protected IPluginScheduler? Scheduler => _scheduler;

    protected IPluginLogger? Logger { get; private set; }
    private readonly object _workingLock = new();
    private bool _isWorking;

    /// <summary>是否正在工作（收到 activity 事件后置位，收到 stop / session_end 后复位）。</summary>
    public bool IsWorking
    {
        get { lock (_workingLock) return _isWorking; }
    }

    private string WorkingIdleJobId => $"{Id}_working_idle";

    /// <summary>
    /// 启动监听。
    /// 基类设置 _isRunning = true，子类实现具体的监听逻辑。
    /// </summary>
    public virtual void Start(IPluginHost host, IPluginScheduler scheduler)
    {
        _host = host;
        _scheduler = scheduler;
        Logger = host.Logger.For(GetType().Name);
        _localizer ??= host.Localizer.For("Localization.AgentHooksPlugin");
        _isRunning = true;
    }

    /// <summary>
    /// 停止监听。
    /// 基类设置 _isRunning = false，子类清理资源。
    /// </summary>
    public virtual void Stop()
    {
        _isRunning = false;
        StopWorking();
        _scheduler?.Unregister(WorkingIdleJobId);
        _scheduler = null;
        _host = null;
        Logger = null;
    }

    /// <summary>处理一条事件（由子类在捕获到事件时调用，统一路由到宿主队列）</summary>
    protected void DispatchEvent(IPluginHost host, string type, string title, string text, int durationMs)
    {
        if (!_isRunning) return;

        switch (type)
        {
            case "session_start":
            case "working":
            case "bash":
            case "command":
            case "file":
            case "file_change":
                StartWorking();
                break;

            case "stop":
                StopWorking();
                break;
        }

        host.EnqueueThought(new ThoughtMessage
        {
            Title = title,
            Text = text,
            DurationMs = durationMs,
        });
    }

    /// <summary>处理 session_end 事件（停止动画，收工排队不冲掉前面的消息）</summary>
    protected void DispatchSessionEnd(IPluginHost host)
    {
        StopWorking();
        host.EnqueueThought(new ThoughtMessage
        {
            Title = Name,
            Text = T("WorkDone"),
            DurationMs = 3000,
        });
    }

    /// <summary>进入工作状态，播放工作动画</summary>
    protected void StartWorking()
    {
        var host = _host;
        if (!_isRunning || host == null) return;

        lock (_workingLock)
        {
            _isWorking = true;
            host.StartAnimation(PetAnimation.Running);

            Scheduler?.Unregister(WorkingIdleJobId);
            if (WorkingIdleTimeoutMs <= 0) return;

            Scheduler?.RegisterOnce(
                WorkingIdleJobId,
                TimeSpan.FromMilliseconds(WorkingIdleTimeoutMs),
                () =>
                {
                    StopWorking();
                    return Task.CompletedTask;
                },
                $"⏱️ {Name} 工作状态超时恢复");
        }
    }

    /// <summary>退出工作状态，恢复待机动画</summary>
    protected void StopWorking()
    {
        var host = _host;

        lock (_workingLock)
        {
            if (!_isWorking) return;
            _isWorking = false;
        }

        Scheduler?.Unregister(WorkingIdleJobId);
        host?.StopAnimation();
    }

    public virtual void Dispose() { Stop(); }
}
