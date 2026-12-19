using yopet.Core.Interfaces;
using yopet.Sdk;

namespace AgentHooksPlugin;

/// <summary>
/// Agent Hook 提供者基类 —— 每种 AI 助手（Reasonix、Claude Code 等）
/// 继承此类实现自己的事件监听逻辑。新增 Provider 只需新建一个子类。
/// </summary>
public abstract class HookProviderBase : IDisposable
{
    private ILocalizer? _localizer;
    private IDispatcherService? _dispatcher;

    /// <summary>由插件在注册 Provider 时注入已绑定前缀的本地化器。</summary>
    internal void SetLocalizer(ILocalizer localizer) => _localizer = localizer;

    /// <summary>由插件在注册 Provider 时注入 UI 线程调度服务（与 Logger/本地化同级能力）。</summary>
    internal void SetDispatcher(IDispatcherService dispatcher) => _dispatcher = dispatcher;

    /// <summary>UI 线程调度服务：<c>Post</c> 投递、<c>InvokeAsync</c> 等待。</summary>
    protected IDispatcherService Dispatcher => _dispatcher ?? NullDispatcherService.Instance;

    /// <summary>取当前语言的 Agent Hooks 词条</summary>
    protected string T(string key) => _localizer?.Get(key) ?? key;

    /// <summary>唯一标识（如 "reasonix"、"claude"）</summary>
    public abstract string Id { get; }

    /// <summary>显示名称（如 "Reasonix Code"）</summary>
    public abstract string Name { get; }

    /// <summary>Emoji 图标</summary>
    public abstract string Emoji { get; }

    /// <summary>简短描述</summary>
    public abstract string Description { get; }

    /// <summary>当前状态（"运行中" / "已暂停" / "未启动"）</summary>
    public virtual string Status => _isRunning ? T("StatusRunning") : T("StatusPaused");

    /// <summary>该 Provider 的配置定义（注册到主程序配置页）</summary>
    public abstract PluginConfigSection ConfigSection { get; }

    /// <summary>配置键名前缀（如 "reasonix_"），用于隔离各 Provider 的配置</summary>
    public abstract string ConfigPrefix { get; }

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
