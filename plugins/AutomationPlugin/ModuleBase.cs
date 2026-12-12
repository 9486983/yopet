using yopet.Core.Interfaces;
using yopet.Sdk;

namespace Automation;

/// <summary>
/// 子模块基类 —— 复用插件上下文（日志 / 本地化 / 调度 / 配置 / 事件），
/// 但**不实现 <see cref="IPlugin"/>**，避免被 PluginLoader 当成独立插件加载。
/// </summary>
internal abstract class ModuleBase
{
    protected ModuleBase(PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        Logger = context.Logger;
        _localizer = context.Localizer;
        Scheduler = context.Scheduler;
        Config = context.Config;
        Dispatcher = context.Dispatcher;
        Events = context.Events;
    }

    private readonly ILocalizer _localizer;

    protected IPluginLogger Logger { get; }

    protected IPluginScheduler Scheduler { get; }

    protected IPluginConfig Config { get; }

    protected IDispatcherService Dispatcher { get; }

    protected IPluginEvents Events { get; }

    /// <summary>读取当前语言的插件词条（前缀已绑定到本程序集）。</summary>
    protected string T(string key) => _localizer.Get(key);
}
