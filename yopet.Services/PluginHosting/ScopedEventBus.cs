using yopet.Sdk;
using yopet.Services.Events;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 插件级事件总线视图 —— 订阅自动带上插件名，作用域释放时一并解除。
/// 与 <see cref="ScopedPluginScheduler"/> 同构：插件拿到的能力都带自己的作用域。
/// </summary>
internal sealed class ScopedEventBus : IEventBus, IDisposable
{
    private readonly PluginEventBus _root;
    private readonly string _owner;
    private readonly List<IDisposable> _subscriptions = [];
    private bool _disposed;

    public ScopedEventBus(PluginEventBus root, string owner)
    {
        _root = root;
        _owner = owner;
    }

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : class
    {
        var subscription = _root.Subscribe(_owner, handler);
        lock (_subscriptions) _subscriptions.Add(subscription);
        return subscription;
    }

    public void Publish<TEvent>(TEvent payload) where TEvent : class => _root.Publish(payload);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        List<IDisposable> pending;
        lock (_subscriptions)
        {
            pending = [.. _subscriptions];
            _subscriptions.Clear();
        }

        foreach (var subscription in pending)
        {
            try { subscription.Dispose(); } catch { }
        }

        // 兜底：插件自己直接持有了根订阅的情况
        _root.UnregisterAll(_owner);
    }
}
