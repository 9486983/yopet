namespace AirPodsPlugin.Core;

/// <summary>
/// 插件级的「哪几副 AirPods 现在连着电脑」跟踪：给每副已知的 AirPods（已配对的、广播里见过的）
/// 挂一个常驻的 <see cref="BluetoothConnectionMonitor"/>，连上 / 断开时立刻回调。
/// 弹窗里的「连接 / 断开连接」按钮、以及「已连接时单击宠物弹 AirPods 页面」都用它。
/// 回调在后台线程触发。
/// </summary>
internal sealed class AirPodsConnectionTracker : IDisposable
{
    private sealed class TrackedDevice
    {
        public required BluetoothConnectionMonitor Monitor { get; init; }
        public bool Connected { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<ulong, TrackedDevice> _devices = new();
    private bool _disposed;

    /// <summary>连接状态变化：(耳机地址, true = 已连接)。</summary>
    public event Action<ulong, bool>? Changed;

    /// <summary>开始盯住一副耳机（幂等：同一地址只建一个监听）。</summary>
    public void Track(ulong address)
    {
        if (address == 0)
            return;

        BluetoothConnectionMonitor monitor;
        lock (_gate)
        {
            if (_disposed || _devices.ContainsKey(address))
                return;

            monitor = new BluetoothConnectionMonitor();
            monitor.Changed += connected => OnMonitorChanged(address, connected);
            _devices[address] = new TrackedDevice { Monitor = monitor };
        }

        monitor.Start(address);
    }

    /// <summary>这副耳机现在是不是连着电脑（不在跟踪列表里的地址算没连）。</summary>
    public bool IsConnected(ulong address)
    {
        lock (_gate)
            return _devices.TryGetValue(address, out var device) && device.Connected;
    }

    /// <summary>找一副当前连着的耳机；一副都没有时返回 false。</summary>
    public bool TryGetConnected(out ulong address)
    {
        lock (_gate)
        {
            foreach (var (key, device) in _devices)
            {
                if (!device.Connected)
                    continue;
                address = key;
                return true;
            }
        }

        address = 0;
        return false;
    }

    private void OnMonitorChanged(ulong address, bool connected)
    {
        lock (_gate)
        {
            if (_disposed || !_devices.TryGetValue(address, out var device))
                return;
            device.Connected = connected;
        }

        Changed?.Invoke(address, connected);
    }

    public void Dispose()
    {
        List<BluetoothConnectionMonitor> monitors;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            monitors = new List<BluetoothConnectionMonitor>(_devices.Count);
            foreach (var device in _devices.Values)
                monitors.Add(device.Monitor);
            _devices.Clear();
        }

        foreach (var monitor in monitors)
            monitor.Dispose();
    }
}
