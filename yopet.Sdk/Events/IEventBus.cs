namespace yopet.Sdk;

/// <summary>
/// 强类型事件总线 —— 替代「字符串键 + <c>Delegate</c>」的 <see cref="PluginEventPool"/> 用法。
///
/// 与事件池的分工：
///   - 事件池：宿主定义的少数交互事件（悬浮/单击/双击），按事件名注册，用于优先级与冲突提示；
///   - 事件总线：任意 **有载荷的领域事件**（文件已转换、额度已刷新…），编译期有类型、有 payload 契约。
///
/// 订阅由插件作用域持有，插件卸载时自动解除，不会留下悬挂回调。
/// </summary>
public interface IEventBus
{
    /// <summary>订阅事件；<c>Dispose</c> 返回值即取消订阅。</summary>
    IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : class;

    /// <summary>发布事件。处理器异常被隔离，不会影响发布方。</summary>
    void Publish<TEvent>(TEvent payload) where TEvent : class;
}

/// <summary>常用事件载荷 —— 插件可以订阅，也可以自定义自己的事件类型。</summary>
public sealed record PetClickedEvent(DateTimeOffset At);

/// <summary>宠物被双击</summary>
public sealed record PetDoubleClickedEvent(DateTimeOffset At);

/// <summary>文件被拖入（管线执行前后均可发布）</summary>
public sealed record FilesDroppedEvent(IReadOnlyList<string> Paths, bool Handled);

/// <summary>插件完成了一次有结果的工作（用于跨插件协作）</summary>
public sealed record PluginWorkDoneEvent(string PluginName, string Summary);
