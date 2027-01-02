using System.Globalization;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace AirPodsPlugin.Core;

/// <summary>
/// 进程内的 BLE 广播监听（WinRT BluetoothLEAdvertisementWatcher）：
/// 收到 Apple（company id 0x004C）厂商广播就解析成 <see cref="AirPodsAdvertisement"/> 抛给上层；
/// 顺带枚举系统里已配对的蓝牙设备名（弹窗标题要用耳机在系统里的名字）。
/// 插件工程因此用 net10.0-windows TFM，WinRT 投影程序集放在 plugins/deps 下按需加载（见 PluginModule）。
/// 事件在后台线程触发。
/// </summary>
internal sealed class AdvertisementWatcher : IDisposable
{
    private const int AppleCompanyId = 0x004C;
    private const int RestartDelaySeconds = 3;

    private readonly object _gate = new();
    private BluetoothLEAdvertisementWatcher? _watcher;
    private CancellationTokenSource? _restartCts;
    private bool _wantRunning;
    private bool _disposed;

    /// <summary>收到并解析成功一条 Apple 邻近配对广播。</summary>
    public event Action<AirPodsAdvertisement>? AdvertisementReceived;

    /// <summary>系统里一个已配对蓝牙设备的名称与其地址。</summary>
    public event Action<string, ulong>? PairedDeviceFound;

    /// <summary>诊断信息（监听启动失败、被系统停掉、枚举失败等）。</summary>
    public event Action<string>? Warning;

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _wantRunning)
                return;

            _wantRunning = true;
            StartWatcherLocked();
        }

        EnumeratePairedDevices();
    }

    public void Stop()
    {
        lock (_gate)
        {
            _wantRunning = false;
            _restartCts?.Cancel();
            _restartCts?.Dispose();
            _restartCts = null;
            StopWatcherLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _wantRunning = false;
            _restartCts?.Cancel();
            _restartCts?.Dispose();
            _restartCts = null;
            StopWatcherLocked();
        }
    }

    private void StartWatcherLocked()
    {
        try
        {
            var watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active,
            };
            watcher.Received += OnReceived;
            watcher.Stopped += OnStopped;
            watcher.Start();
            _watcher = watcher;
        }
        catch (Exception ex)
        {
            _watcher = null;
            Warning?.Invoke($"BLE 广播监听启动失败：{ex.Message}");
        }
    }

    private void StopWatcherLocked()
    {
        var watcher = _watcher;
        _watcher = null;
        if (watcher is null)
            return;

        watcher.Received -= OnReceived;
        watcher.Stopped -= OnStopped;
        try
        {
            watcher.Stop();
        }
        catch
        {
            // 已经停了或蓝牙适配器不可用
        }
    }

    private void OnReceived(BluetoothLEAdvertisementWatcher sender,
        BluetoothLEAdvertisementReceivedEventArgs args)
    {
        try
        {
            foreach (var section in args.Advertisement.ManufacturerData)
            {
                if (section.CompanyId != AppleCompanyId)
                    continue;

                var bytes = ReadBytes(section.Data);
                if (bytes.Length == 0)
                    continue;

                var rssi = (sbyte)Math.Clamp((int)args.RawSignalStrengthInDBm, -128, 127);
                if (AirPodsProtocol.TryParse(rssi, bytes, out var adv) && adv is not null)
                    AdvertisementReceived?.Invoke(adv);
            }
        }
        catch (Exception ex)
        {
            Warning?.Invoke($"处理蓝牙广播失败：{ex.Message}");
        }
    }

    /// <summary>蓝牙被关掉 / 适配器重置时系统会停掉监听：还在启用状态就过几秒重开。</summary>
    private void OnStopped(BluetoothLEAdvertisementWatcher sender,
        BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        lock (_gate)
        {
            if (args.Error == BluetoothError.Success || _disposed || !_wantRunning)
                return;

            // 后面的重启会新建 watcher，这个先摘掉
            sender.Received -= OnReceived;
            sender.Stopped -= OnStopped;
            _watcher = null;

            _restartCts?.Cancel();
            _restartCts?.Dispose();
            var cts = new CancellationTokenSource();
            _restartCts = cts;

            Warning?.Invoke($"BLE 广播监听被系统停止（{args.Error}），{RestartDelaySeconds} 秒后重试");

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(RestartDelaySeconds), cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                lock (_gate)
                {
                    if (_disposed || !_wantRunning || _watcher is not null)
                        return;

                    StartWatcherLocked();
                }
            });
        }
    }

    /// <summary>把系统里已配对的蓝牙设备（名字 + 地址）报上来：弹窗标题用它显示耳机的真实名字，
    /// 一对多副耳机时靠地址区分是哪一副。</summary>
    /// <remarks>
    /// 这里故意不用 async/await：异步状态机会把 WinRT 类型（IAsyncOperation 等）变成字段，
    /// 宿主加载插件时做类型扫描（Assembly.GetTypes）会因为解析不到 WinRT 投影程序集而整个插件加载失败。
    /// 改用 Completed 回调后，WinRT 类型只出现在方法体里，不影响类型加载。
    /// </remarks>
    private void EnumeratePairedDevices()
    {
        try
        {
            var selector = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var operation = DeviceInformation.FindAllAsync(
                selector,
                new[] { "System.Devices.Aep.DeviceAddress" },
                DeviceInformationKind.AssociationEndpoint);
            operation.Completed = (info, status) =>
            {
                try
                {
                    if (status != AsyncStatus.Completed || info is null)
                        return;

                    foreach (var device in info.GetResults())
                    {
                        if (string.IsNullOrWhiteSpace(device.Name))
                            continue;

                        ulong address = 0;
                        if (device.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out var raw)
                            && raw is string text)
                            ulong.TryParse(text.Replace(":", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out address);

                        PairedDeviceFound?.Invoke(device.Name, address);
                    }
                }
                catch (Exception ex)
                {
                    Warning?.Invoke($"枚举已配对蓝牙设备失败：{ex.Message}");
                }
            };
        }
        catch (Exception ex)
        {
            Warning?.Invoke($"枚举已配对蓝牙设备失败：{ex.Message}");
        }
    }

    private static byte[] ReadBytes(IBuffer buffer)
    {
        var length = (int)buffer.Length;
        if (length <= 0)
            return [];

        var bytes = new byte[length];
        using var reader = DataReader.FromBuffer(buffer);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
