using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 已加载的插件实例 —— 领域对象：聚合插件对象、来源 dll 路径与可卸载的加载上下文，
/// 并封装插件的清理与程序集卸载操作（热重载的基础单元）。
/// </summary>
public sealed class LoadedPlugin
{
    /// <summary>单个插件清理钩子的最长等待时间：插件清理卡住不能拖垮整个刷新流程。</summary>
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(3);

    // 注意：_alc / _plugin 不能是 readonly —— BeginUnload 里必须把强引用清掉。
    // 否则热重载等待期间旧 LoadedPlugin 还在列表里，它自己就会把插件实例和 ALC 吊住，
    // 弱引用永远活着，每个插件都会白白等到超时（旧实现每个插件卡 5 秒的根因）。
    private AssemblyLoadContext? _alc;
    private IPlugin? _plugin;
    private PluginServiceProvider? _services;
    private WeakReference? _alcRef;

    // 元数据缓存：卸载等待期间插件实例已释放，日志/告警仍需要能读到插件名
    private readonly string _cachedName;
    private readonly string _cachedVersion;
    private readonly string _cachedDescription;
    private readonly PluginPermissions _cachedPermissions;

    /// <summary>插件对象（发起卸载后为 null）</summary>
    public IPlugin Plugin =>
        _plugin ?? throw new InvalidOperationException($"插件 [{Name}] 已发起卸载，实例已释放");

    /// <summary>插件 dll 来源路径</summary>
    public string DllPath { get; }

    /// <summary>插件名（实例存活时随插件动态读取，卸载后回退到构造时缓存）</summary>
    public string Name => _plugin?.Name ?? _cachedName;

    /// <summary>插件版本</summary>
    public string Version => _plugin?.Version ?? _cachedVersion;

    /// <summary>插件描述</summary>
    public string Description => _plugin?.Description ?? _cachedDescription;

    /// <summary>程序集加载 + 实例构造耗时（毫秒）</summary>
    public double LoadMs { get; internal set; }

    /// <summary><c>InitializeAsync</c> 耗时（毫秒）</summary>
    public double InitMs { get; internal set; }

    /// <summary>初始化失败原因（成功为 null）</summary>
    public string? Error { get; internal set; }

    /// <summary>静态扫出的「用了但没声明」的权限（None 表示声明完整）</summary>
    public PluginPermissions UndeclaredPermissions { get; internal set; }

    /// <summary>插件在 <c>[Plugin(...)]</c> 上声明的权限</summary>
    public PluginPermissions Permissions =>
        _plugin?.GetType().GetCustomAttribute<PluginAttribute>()?.Permissions ?? _cachedPermissions;

    internal LoadedPlugin(IPlugin plugin, string dllPath, AssemblyLoadContext alc,
        PluginServiceProvider? services = null)
    {
        _plugin = plugin;
        DllPath = dllPath;
        _alc = alc;
        _services = services;
        _cachedName = plugin.Name;
        _cachedVersion = plugin.Version;
        _cachedDescription = plugin.Description;
        _cachedPermissions = plugin.GetType().GetCustomAttribute<PluginAttribute>()?.Permissions
                             ?? PluginPermissions.None;
    }

    /// <summary>
    /// 调用插件清理钩子。单个插件清理异常或超时都不影响后续清理流程。
    /// </summary>
    public async Task CleanupAsync()
    {
        try
        {
            if (_plugin is not { } plugin) return;
            await plugin.CleanupAsync().WaitAsync(CleanupTimeout).ConfigureAwait(false);
        }
        catch
        {
            // 插件清理失败/超时不阻断热重载流程
        }
        finally
        {
            // 释放插件级服务作用域，并自动注销该插件遗留的全部定时任务；同时松开对作用域的引用
            var services = _services;
            _services = null;
            services?.Dispose();
        }
    }

    /// <summary>
    /// 发起程序集卸载（不阻塞），之后用 <see cref="IsUnloaded"/> 轮询是否完成。
    /// 重复调用无副作用。调用前应先完成 <see cref="CleanupAsync"/>。
    /// </summary>
    public void BeginUnload()
    {
        if (_alcRef is not null) return;
        var alc = _alc;
        if (alc is null) return;

        // 先松开所有指向插件世界的强引用：插件实例、服务作用域、ALC 本身
        _plugin = null;
        _services = null;
        _alc = null;

        // trackResurrection=true：WeakReference 在终结后仍能反映 ALC 存活，用于精确检测卸载完成
        _alcRef = new WeakReference(alc, trackResurrection: true);
        alc.Unload();
    }

    /// <summary>程序集是否已经卸载完成（尚未发起卸载时也返回 true）。</summary>
    public bool IsUnloaded => _alcRef is null || !_alcRef.IsAlive;

    /// <summary>
    /// 卸载插件程序集并阻塞等待卸载完成（释放 dll 文件锁，供重新加载替换文件）。
    /// 注意：阻塞等待期间会强制 GC，不要在 UI 线程调用；热重载流程走 <see cref="BeginUnload"/> + 批量等待。
    /// </summary>
    /// <param name="timeoutMs">卸载等待超时（毫秒）</param>
    /// <returns>true=在超时内卸载成功；false=仍有引用泄漏</returns>
    public bool UnloadAndWait(int timeoutMs = 1500)
    {
        BeginUnload();

        var sw = Stopwatch.StartNew();
        while (!IsUnloaded && sw.ElapsedMilliseconds < timeoutMs)
        {
            Thread.Sleep(20);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return IsUnloaded;
    }
}
