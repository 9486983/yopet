using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>进程内插件能力注册表（线程安全）。</summary>
public sealed class PluginServiceRegistry : IPluginServiceRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<Type, Entry> _services = new();

    public void Register<TService>(TService service, string owner) where TService : class
    {
        ArgumentNullException.ThrowIfNull(service);

        lock (_gate)
        {
            _services[typeof(TService)] = new Entry(service, owner ?? "");
        }
    }

    public void Unregister<TService>(string owner) where TService : class
    {
        lock (_gate)
        {
            if (_services.TryGetValue(typeof(TService), out var entry)
                && string.Equals(entry.Owner, owner ?? "", StringComparison.Ordinal))
            {
                _services.Remove(typeof(TService));
            }
        }
    }

    public TService? Get<TService>() where TService : class
    {
        lock (_gate)
        {
            return _services.TryGetValue(typeof(TService), out var entry)
                ? entry.Service as TService
                : null;
        }
    }

    public bool IsRegistered<TService>() where TService : class
    {
        lock (_gate)
        {
            return _services.ContainsKey(typeof(TService));
        }
    }

    private sealed record Entry(object Service, string Owner);
}
