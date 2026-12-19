using yopet.Services.DependencyInjection;
using yopet.Sdk;

namespace yopet.Services.Events;

/// <summary>
/// 强类型事件总线的根实现 —— 按事件类型分桶，按插件名归属。
///
/// 设计要点：
///   - 订阅时记录 owner（插件名），插件卸载时 <see cref="UnregisterAll"/> 一次清干净；
///   - 发布时先取快照再在锁外调用处理器，处理器异常只记日志，不影响发布方与其它订阅者；
///   - 没有装箱：<c>Publish&lt;T&gt;</c> 用强类型委托直接调用。
/// </summary>
[AutoRegister]
public sealed class PluginEventBus : IEventBus
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Type, List<Entry>> _handlers = new();

    private readonly IPluginLogger? _logger;

    public PluginEventBus(IPluginLogger? logger = null)
    {
        _logger = logger?.For("EventBus");
    }

    /// <summary>根订阅（不归属任何插件，宿主自用）。</summary>
    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : class
        => Subscribe(null, handler);

    /// <summary>带归属的订阅 —— 供插件作用域（<c>ScopedEventBus</c>）包装使用。</summary>
    public IDisposable Subscribe<TEvent>(string? owner, Action<TEvent> handler) where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(handler);

        var entry = new Entry(owner, handler);
        lock (_gate)
        {
            if (!_handlers.TryGetValue(typeof(TEvent), out var list))
            {
                list = [];
                _handlers[typeof(TEvent)] = list;
            }
            list.Add(entry);
        }

        return new Subscription(this, typeof(TEvent), entry);
    }

    public void Publish<TEvent>(TEvent payload) where TEvent : class
    {
        Entry[] snapshot;
        lock (_gate)
        {
            snapshot = _handlers.TryGetValue(typeof(TEvent), out var list)
                ? list.ToArray()
                : [];
        }

        foreach (var entry in snapshot)
        {
            try
            {
                ((Action<TEvent>)entry.Handler)(payload);
            }
            catch (Exception ex)
            {
                _logger?.Error($"事件处理器失败 [{typeof(TEvent).Name}] ← {entry.Owner ?? "host"}", ex);
            }
        }
    }

    /// <summary>注销某个插件的全部订阅（热重载/卸载时调用）。</summary>
    public void UnregisterAll(string owner)
    {
        lock (_gate)
        {
            foreach (var list in _handlers.Values)
                list.RemoveAll(e => string.Equals(e.Owner, owner, StringComparison.Ordinal));
        }
    }

    private void Remove(Type eventType, Entry entry)
    {
        lock (_gate)
        {
            if (_handlers.TryGetValue(eventType, out var list))
                list.Remove(entry);
        }
    }

    private sealed record Entry(string? Owner, Delegate Handler);

    private sealed class Subscription : IDisposable
    {
        private PluginEventBus? _bus;
        private readonly Type _eventType;
        private readonly Entry _entry;

        public Subscription(PluginEventBus bus, Type eventType, Entry entry)
        {
            _bus = bus;
            _eventType = eventType;
            _entry = entry;
        }

        public void Dispose()
        {
            var bus = Interlocked.Exchange(ref _bus, null);
            bus?.Remove(_eventType, _entry);
        }
    }
}
