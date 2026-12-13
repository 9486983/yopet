using yopet.Core.Models;

namespace yopet.Sdk;

/// <summary>
/// 宿主提供给插件的基础设施服务（日志、本地化、调度、事件池、清单）。
/// 与 <see cref="IPluginHost"/> 的其它部分互不依赖 —— 只需要日志的组件可以只接收本接口。
/// </summary>
public interface IPluginServices
{
    /// <summary>插件日志对象（所有日志方法放这里）</summary>
    IPluginLogger Logger { get; }

    /// <summary>插件本地化对象（所有文本读取放这里）</summary>
    ILocalizer Localizer { get; }

    /// <summary>定时任务（全局唯一调度器；插件禁止自建 Timer）</summary>
    IPluginScheduler Scheduler { get; }

    /// <summary>插件事件池 —— 悬浮/点击等常用事件统一在此注册（含冲突检测、优先级）</summary>
    PluginEventPool Events { get; }

    /// <summary>已加载的插件信息列表（只读展示用）</summary>
    IReadOnlyList<PluginInfo> LoadedPlugins { get; }

    /// <summary>当前已注册的全部插件配置分区（按注册顺序，可用于统一设置页）</summary>
    IReadOnlyList<PluginConfigSection> PluginConfigSections { get; }
}
