using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Foundation;

namespace AirPodsPlugin.Core;

/// <summary>
/// 蓝牙耳机「连接 / 断开」：
/// - 连接：和 Windows 设置里那个连接按钮同一机制 —— 给这副耳机的蓝牙音频内核流（KS）过滤器
///   发 KSPROPSETID_BtAudio 的 ONESHOT_RECONNECT 属性；
/// - 断开：给本地蓝牙无线电发 IOCTL_BTH_DISCONNECT_DEVICE；
/// - 状态：<see cref="BluetoothConnectionMonitor"/> 靠 BluetoothDevice.ConnectionStatusChanged 实时更新。
/// 注意：WinRT 异步调用都用 Completed 回调包成 Task，不写 async/await —— 原因见 Core/AdvertisementWatcher.cs 的类注释。
/// </summary>
internal static class BluetoothAudio
{
    private const string ContainerIdProperty = "System.Devices.Aep.ContainerId";
    private const string DeviceAddressProperty = "System.Devices.Aep.DeviceAddress";

    private const uint OneShotReconnect = 0;
    private const uint KsPropertyTypeGet = 1;

    private static readonly Guid KsPropertySetBtAudio = new("7fa06c40-b8f6-4c7e-8556-e8c33a12e54d");

    // ── 广播（随机私有地址）→ 已配对设备（经典地址） 的对应关系 ──

    private static readonly object ModelCacheLock = new();
    private static readonly Regex ApplePidRegex = new(@"VID&0001004C_PID&([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InstanceAddressRegex = new(@"&([0-9A-F]{12})_", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static Dictionary<ushort, List<ulong>>? _modelAddressCache;
    private static long _modelAddressCacheAt;
    private const long ModelCacheMs = 3000;

    /// <summary>
    /// 按 Apple 型号 ID（广播里的 0x2013 / 0x200F 等）找对应已配对设备的经典蓝牙地址；找不到返回 0。
    /// AirPods 广播里用的是随机轮换的私有地址，和系统里配对的设备地址对不上，
    /// 但 PnP 设备实例名里同时带着型号 PID 和经典地址：
    ///   BTHENUM\{0000110b-…}_VID&0001004C_PID&2013\7&…&0&F84D894879A3_C00000000
    /// 靠它把「正在开盖的是哪副耳机」对上号（结果缓存几秒：开盖期间广播很密）。
    /// </summary>
    public static ulong FindPairedAddressByModel(ushort modelId)
    {
        var map = GetModelAddressMap();
        return map.TryGetValue(modelId, out var addresses) && addresses.Count > 0
            ? addresses[0]
            : 0;
    }

    /// <summary>系统里已配对的 AirPods / Beats（型号 ID + 经典地址），来自 PnP 实例名；用于常驻跟踪连接状态。</summary>
    public static IReadOnlyList<(ushort ModelId, ulong Address)> FindPairedAirPods()
    {
        var result = new List<(ushort, ulong)>();
        foreach (var (modelId, addresses) in GetModelAddressMap())
        {
            if (!AirPodsProtocol.IsKnownModel(modelId))
                continue;
            foreach (var address in addresses)
                result.Add((modelId, address));
        }
        return result;
    }

    /// <summary>PnP 里 Apple 设备的「型号 ID → 经典地址」映射（带缓存，返回副本）。</summary>
    private static Dictionary<ushort, List<ulong>> GetModelAddressMap()
    {
        lock (ModelCacheLock)
        {
            var now = Environment.TickCount64;
            if (_modelAddressCache is null || now - _modelAddressCacheAt > ModelCacheMs)
            {
                _modelAddressCache = ReadAppleModelAddresses();
                _modelAddressCacheAt = now;
            }

            var copy = new Dictionary<ushort, List<ulong>>(_modelAddressCache.Count);
            foreach (var (modelId, addresses) in _modelAddressCache)
                copy[modelId] = new List<ulong>(addresses);
            return copy;
        }
    }

    private static Dictionary<ushort, List<ulong>> ReadAppleModelAddresses()
    {
        var result = new Dictionary<ushort, List<ulong>>();
        try
        {
            var hr = CM_Get_Device_ID_List_Size(out var length, "BTHENUM", 0);
            if (hr != 0 || length == 0)
                return result;

            var buffer = new char[length];
            hr = CM_Get_Device_ID_List("BTHENUM", buffer, length, 0);
            if (hr != 0)
                return result;

            foreach (var id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var pidMatch = ApplePidRegex.Match(id);
                if (!pidMatch.Success)
                    continue;
                if (!ushort.TryParse(pidMatch.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var modelId))
                    continue;

                var addressMatch = InstanceAddressRegex.Match(id);
                if (!addressMatch.Success)
                    continue;
                if (!ulong.TryParse(addressMatch.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var address) || address == 0)
                    continue;

                if (!result.TryGetValue(modelId, out var list))
                {
                    list = new List<ulong>();
                    result[modelId] = list;
                }
                if (!list.Contains(address))
                    list.Add(address);
            }
        }
        catch
        {
            // 枚举失败就当作没有对应设备
        }

        return result;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_Size(out uint length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List(string filter, [Out] char[] buffer, uint bufferLength, uint flags);

    // ── 连接 ──

    /// <summary>
    /// 请求系统连接指定地址的已配对耳机；返回请求是否被接受（系统随后自己去建立连接，一般 1~3 秒连上）。
    /// 设备没配对 / 没有音频端点 / 系统拒绝时返回 false。
    /// </summary>
    public static async Task<bool> ReconnectAsync(ulong address)
    {
        var container = await FindContainerIdAsync(address).ConfigureAwait(false);
        return container is { } id && ReconnectByContainer(id);
    }

    /// <summary>
    /// 这副耳机的音频输出（A2DP）端点现在是不是就绪（ACTIVE，系统能往它放声音）。
    /// 免提电话（HFP）端点不算；找不到对应端点（还没被系统创建出来）返回 false。
    /// </summary>
    public static async Task<bool> IsAudioEndpointActiveAsync(ulong address)
    {
        var container = await FindContainerIdAsync(address).ConfigureAwait(false);
        if (container is not { } containerId)
            return false;

        try
        {
            var enumerator = CreateEnumerator();
            enumerator.EnumAudioEndpoints(0 /*eRender*/, 0x1 | 0x2 | 0x4 | 0x8, out var collection);
            collection.GetCount(out var count);

            for (uint i = 0; i < count; i++)
            {
                collection.Item(i, out var endpoint);
                if (TryGetContainerId(endpoint) != containerId)
                    continue;

                var filterId = TryGetFilterId(endpoint);
                if (string.IsNullOrEmpty(filterId)
                    || filterId.StartsWith("BTHHFENUM", StringComparison.OrdinalIgnoreCase))
                    continue; // 免提电话（HFP）端点不算，要的是放音乐的 A2DP 端点

                endpoint.GetState(out var state);
                if (state == 1 /*DEVICE_STATE_ACTIVE*/)
                    return true;
            }
        }
        catch (COMException)
        {
            // 查不到就当没就绪
        }

        return false;
    }

    /// <summary>已配对设备的容器 ID（拿来和音频端点的容器 ID 对上号）。</summary>
    private static Task<Guid?> FindContainerIdAsync(ulong address)
    {
        var tcs = new TaskCompletionSource<Guid?>();
        try
        {
            var operation = DeviceInformation.FindAllAsync(
                BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                new[] { ContainerIdProperty, DeviceAddressProperty },
                DeviceInformationKind.AssociationEndpoint);
            operation.Completed = (info, status) =>
            {
                try
                {
                    if (status != AsyncStatus.Completed || info is null)
                    {
                        tcs.TrySetResult(null);
                        return;
                    }

                    Guid? found = null;
                    foreach (var device in info.GetResults())
                    {
                        var props = device.Properties;
                        if (!props.TryGetValue(DeviceAddressProperty, out var raw) || raw is not string text)
                            continue;
                        if (!ulong.TryParse(text.Replace(":", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var deviceAddress)
                            || deviceAddress != address)
                            continue;

                        if (props.TryGetValue(ContainerIdProperty, out var c) && c is Guid containerGuid && containerGuid != Guid.Empty)
                            found = containerGuid;
                        break;
                    }

                    tcs.TrySetResult(found);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            };
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }

        return tcs.Task;
    }

    private static bool ReconnectByContainer(Guid containerId)
    {
        var filterIds = new List<string>();

        try
        {
            var enumerator = CreateEnumerator();
            // eAll + 已启用/未连接（UNPLUGGED）的端点：耳机没连上时端点就处在 UNPLUGGED 状态
            enumerator.EnumAudioEndpoints(2 /*All*/, 0x1 | 0x8, out var collection);
            collection.GetCount(out var count);

            for (uint i = 0; i < count; i++)
            {
                collection.Item(i, out var endpoint);
                if (TryGetContainerId(endpoint) != containerId)
                    continue;

                var filterId = TryGetFilterId(endpoint);
                if (!string.IsNullOrEmpty(filterId) && !filterIds.Contains(filterId))
                    filterIds.Add(filterId);
            }
        }
        catch (COMException)
        {
            return false;
        }

        var accepted = false;
        foreach (var filterId in filterIds)
            accepted |= SendReconnect(filterId);
        return accepted;
    }

    private static Guid? TryGetContainerId(IMMDevice endpoint)
    {
        try
        {
            endpoint.OpenPropertyStore(0 /*STGM_READ*/, out var store);
            var key = new PropertyKey(ContainerIdKeyFormat, 2);
            store.GetValue(ref key, out var value);
            try
            {
                // VT_CLSID
                return value.VarType == 72 && value.Value != IntPtr.Zero
                    ? Marshal.PtrToStructure<Guid>(value.Value)
                    : null;
            }
            finally
            {
                _ = PropVariantClear(ref value);
            }
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>音频端点挂在哪个内核流过滤器上（蓝牙音频是 BTHENUM / BTHHFENUM 下的设备）。</summary>
    private static string? TryGetFilterId(IMMDevice endpoint)
    {
        try
        {
            var iid = DeviceTopologyIid;
            endpoint.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out var instance);
            var topology = (IDeviceTopology)instance;
            topology.GetConnector(0, out var connector);
            connector.GetDeviceIdConnectedTo(out var filterId);
            return string.IsNullOrWhiteSpace(filterId) ? null : filterId;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static bool SendReconnect(string filterId)
    {
        try
        {
            var enumerator = CreateEnumerator();
            enumerator.GetDevice(filterId, out var filterDevice);
            var iid = KsControlIid;
            filterDevice.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out var instance);
            var ksControl = (IKsControl)instance;

            var property = new KsProperty
            {
                Set = KsPropertySetBtAudio,
                Id = OneShotReconnect,
                Flags = KsPropertyTypeGet,
            };
            var hr = ksControl.KsProperty(ref property, (uint)Marshal.SizeOf<KsProperty>(), IntPtr.Zero, 0, out _);
            return hr >= 0;
        }
        catch (COMException)
        {
            return false;
        }
    }

    // ── 断开 ──

    private const uint IoctlBthDisconnectDevice = 0x41000C;
    private const int ErrorDeviceNotConnected = 1167;

    /// <summary>请系统断开指定地址的蓝牙设备（给本地蓝牙无线电发 IOCTL_BTH_DISCONNECT_DEVICE）。</summary>
    public static Task<bool> DisconnectAsync(ulong address)
    {
        return Task.Run(() =>
        {
            try
            {
                uint findParams = sizeof(uint);
                var find = BluetoothFindFirstRadio(ref findParams, out var radio);
                if (find == IntPtr.Zero)
                    return false;
                BluetoothFindRadioClose(find);

                using (radio)
                {
                    var ok = DeviceIoControl(radio, IoctlBthDisconnectDevice,
                        ref address, sizeof(ulong), IntPtr.Zero, 0, out _, IntPtr.Zero);
                    var error = ok ? 0 : Marshal.GetLastPInvokeError();
                    return ok || error == ErrorDeviceNotConnected;
                }
            }
            catch
            {
                return false;
            }
        });
    }

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstRadio(ref uint findParams, out SafeFileHandle radio);

    [DllImport("bthprops.cpl")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindRadioClose(IntPtr find);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode,
        ref ulong input, uint inputSize, IntPtr output, uint outputSize, out uint bytesReturned, IntPtr overlapped);

    // ── COM 互操作（方法顺序必须和原生 vtable 一致）──

    private const uint ClsCtxAll = 0x17;
    private static readonly Guid MMDeviceEnumeratorClsid = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly Guid DeviceTopologyIid = new("2a07407e-6497-4a18-9787-32f79bd0d98f");
    private static readonly Guid KsControlIid = new("28f54685-06fd-11d2-b27a-00a0c9223196");
    private static readonly Guid ContainerIdKeyFormat = new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c");

    private static IMMDeviceEnumerator CreateEnumerator() =>
        (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(MMDeviceEnumeratorClsid, throwOnError: true)!)!;

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid formatId, uint propertyId)
    {
        public Guid FormatId = formatId;
        public uint PropertyId = propertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort VarType;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public IntPtr Value;
        public IntPtr Value2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KsProperty
    {
        public Guid Set;
        public uint Id;
        public uint Flags;
    }

    [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        void RegisterEndpointNotificationCallback(IntPtr client);
        void UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        void OpenPropertyStore(uint stgmAccess, out IPropertyStore properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }

    [ComImport, Guid("2a07407e-6497-4a18-9787-32f79bd0d98f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        void GetConnectorCount(out uint count);
        void GetConnector(uint index, out IConnector connector);
        void GetSubunitCount(out uint count);
        void GetSubunit(uint index, out IntPtr subunit);
        void GetPartById(uint id, out IntPtr part);
        void GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetSignalPath(IntPtr from, IntPtr to, [MarshalAs(UnmanagedType.Bool)] bool rejectMixedPaths, out IntPtr parts);
    }

    [ComImport, Guid("9c2c4058-23f5-41de-877a-df3af236a09e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        void GetConnectorType(out int type);
        void GetDataFlow(out int flow);
        void ConnectTo(IConnector connectTo);
        void Disconnect();
        void IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
        void GetConnectedTo(out IConnector connectedTo);
        void GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("28f54685-06fd-11d2-b27a-00a0c9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControl
    {
        [PreserveSig]
        int KsProperty(ref KsProperty property, uint propertyLength, IntPtr propertyData, uint dataLength, out uint bytesReturned);

        [PreserveSig]
        int KsMethod(IntPtr method, uint methodLength, IntPtr methodData, uint dataLength, out uint bytesReturned);

        [PreserveSig]
        int KsEvent(IntPtr ksEvent, uint eventLength, IntPtr eventData, uint dataLength, out uint bytesReturned);
    }
}

/// <summary>
/// 实时盯住一副耳机连没连着电脑：BluetoothDevice.ConnectionStatus + ConnectionStatusChanged 事件，
/// 连上 / 断开时马上回调（不用轮询）。回调在后台线程触发。
/// </summary>
internal sealed class BluetoothConnectionMonitor : IDisposable
{
    private readonly object _gate = new();
    private BluetoothDevice? _device;
    private bool _disposed;

    /// <summary>连接状态变化：true = 已连接。</summary>
    public event Action<bool>? Changed;

    public void Start(ulong address)
    {
        if (address == 0)
            return;

        try
        {
            var operation = BluetoothDevice.FromBluetoothAddressAsync(address);
            operation.Completed = (info, status) =>
            {
                try
                {
                    if (status != AsyncStatus.Completed || info is null)
                        return;

                    var device = info.GetResults();
                    if (device is null)
                        return;

                    // 订阅和「报初始状态」放在同一把锁里：
                    // 初始状态不会比事件旧，也不会和 Dispose 的退订打架
                    lock (_gate)
                    {
                        if (_disposed)
                            return;
                        _device = device;
                        device.ConnectionStatusChanged += OnConnectionStatusChanged;
                        Changed?.Invoke(device.ConnectionStatus == BluetoothConnectionStatus.Connected);
                    }
                }
                catch
                {
                    // 拿不到设备就不显示状态变化
                }
            };
        }
        catch
        {
            // 同上
        }
    }

    private void OnConnectionStatusChanged(BluetoothDevice sender, object args)
    {
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(sender, _device))
                return;
            Changed?.Invoke(sender.ConnectionStatus == BluetoothConnectionStatus.Connected);
        }
    }

    public void Dispose()
    {
        BluetoothDevice? device;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            device = _device;
            _device = null;
        }

        if (device is not null)
        {
            try
            {
                device.ConnectionStatusChanged -= OnConnectionStatusChanged;
            }
            catch
            {
                // 设备对象已失效
            }
        }
    }
}
