using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.DependencyInjection;
using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 插件生命周期管理器 —— 负责插件的加载、初始化、清理与热重载编排。
///
/// 设计要点：
///   - 每个插件运行在独立的可卸载 <see cref="AssemblyLoadContext"/> 中，是热重载的前提；
///   - 热重载流程严格按序：清理旧插件 → 注销旧事件 → 重置宿主状态 → 等待程序集卸载
///     （释放 dll 文件锁）→ 重新扫描加载 → 初始化；
///   - 线程安全：插件集合以锁保护，公开只读快照。
/// </summary>
public sealed class PluginLifecycleManager
{
    private readonly List<LoadedPlugin> _plugins = new();
    private readonly object _lock = new();
    private readonly IServiceProvider _services;
    private readonly IPluginScheduler _scheduler;
    private readonly IPluginLogger? _logger;
    private readonly ILocalizer? _localizer;

    public PluginLifecycleManager(IServiceProvider services, IPluginScheduler scheduler,
        IPluginLogger? logger = null, ILocalizer? localizer = null)
    {
        _services = services;
        _scheduler = scheduler;
        _logger = logger;
        _localizer = localizer;
    }

    /// <summary>权限策略：Off 不核验 / Warn 告警仍加载（默认）/ Block 未声明即拒绝加载。</summary>
    public PluginPermissionPolicy PermissionPolicy { get; set; } = PluginPermissionPolicy.Warn;

    /// <summary>因权限策略被拒绝加载的插件（插件名、dll、原因）。</summary>
    public IReadOnlyList<(string Name, string Dll, string Reason)> RejectedPlugins
    {
        get { lock (_lock) return _rejected.ToArray(); }
    }

    private readonly List<(string Name, string Dll, string Reason)> _rejected = new();

    /// <summary>当前已加载的插件对象（只读快照，线程安全）</summary>
    public IReadOnlyList<IPlugin> Plugins
    {
        get
        {
            lock (_lock)
            {
                return _plugins.Select(p => p.Plugin).ToList();
            }
        }
    }

    /// <summary>当前已加载的插件实例（含加载上下文信息，线程安全）</summary>
    public IReadOnlyList<LoadedPlugin> LoadedPlugins
    {
        get
        {
            lock (_lock)
            {
                return _plugins.ToList();
            }
        }
    }

    /// <summary>从目录扫描并加载所有插件（同一 dll 内的多个插件类型会全部加载）</summary>
    public void LoadFromDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
            return;
        }

        foreach (var dllPath in Directory.GetFiles(directory, "*.dll"))
        {
            try
            {
                var context = new AssemblyLoadContext(
                    Path.GetFileNameWithoutExtension(dllPath), isCollectible: true);
                var assembly = context.LoadFromAssemblyPath(dllPath);

                foreach (var type in assembly.GetTypes())
                {
                    if (!typeof(IPlugin).IsAssignableFrom(type) || type.IsAbstract || !type.IsClass)
                        continue;

                    PluginServiceProvider? pluginServices = null;
                    try
                    {
                        var pluginLogger = _logger ?? _services.GetService(typeof(IPluginLogger)) as IPluginLogger;
                        var pluginLocalizer = _localizer ?? _services.GetService(typeof(ILocalizer)) as ILocalizer;
                        if (pluginLogger == null || pluginLocalizer == null)
                            throw new InvalidOperationException("插件服务未初始化：缺少 IPluginLogger 或 ILocalizer");

                        // 每个插件拥有独立的上下文与调度器作用域，jobId 自动加插件前缀，卸载时自动清理
                        pluginServices = new PluginServiceProvider(
                            _services, pluginLogger, pluginLocalizer, _scheduler, type);

                        // 健康信息：加载耗时（ALC + 实例构造）随插件记录，供插件列表/诊断使用
                        var loadWatch = System.Diagnostics.Stopwatch.StartNew();
                        var instance = ActivatorUtilities.CreateInstance(pluginServices, type);
                        loadWatch.Stop();

                        if (instance is not IPlugin plugin)
                        {
                            pluginServices.Dispose();
                            pluginServices = null;
                            continue;
                        }

                        if (_localizer is { } localizer && plugin is IPluginLocalizerAware localizerAware)
                            localizerAware.SetLocalizer(localizer);

                        var declared = plugin.GetType()
                            .GetCustomAttribute<PluginAttribute>()?.Permissions ?? PluginPermissions.None;

                        // 元数据核验：读 dll 引用到的外部能力（不进沙箱，但能把「偷偷用」变成可判定的事）
                        var undeclared = PermissionPolicy == PluginPermissionPolicy.Off
                            ? PluginPermissions.None
                            : PluginPermissionAudit.FindUndeclared(declared, PluginPermissionAudit.Detect(dllPath));

                        // 准入闸门：Block 策略下，声明之外的引用直接不放行
                        if (PermissionPolicy.ShouldReject(undeclared))
                        {
                            _logger?.Error(
                                $"插件 [{plugin.Name}] 被拒绝加载：使用了未声明的权限 {undeclared}"
                                + "（策略 Block；请在 [Plugin(Permissions = ...)] 中声明，或把权限策略改为 Warn）");

                            lock (_lock)
                                _rejected.Add((plugin.Name, Path.GetFileName(dllPath), $"未声明权限: {undeclared}"));

                            pluginServices.Dispose();
                            pluginServices = null;
                            context.Unload();
                            continue;
                        }

                        lock (_lock)
                        {
                            _plugins.Add(new LoadedPlugin(plugin, dllPath, context, pluginServices)
                            {
                                LoadMs = loadWatch.Elapsed.TotalMilliseconds,
                                UndeclaredPermissions = undeclared,
                            });
                        }

                        // 所有权已转移给 LoadedPlugin，避免 finally 重复释放
                        pluginServices = null;

                        _logger?.Info(
                            declared == PluginPermissions.None
                                ? $"已加载插件 [{plugin.Name}] <- {Path.GetFileName(dllPath)}（无外部权限）"
                                : $"已加载插件 [{plugin.Name}] <- {Path.GetFileName(dllPath)}（声明权限: {declared}）");

                        if (undeclared != PluginPermissions.None)
                        {
                            _logger?.Warn(
                                $"插件 [{plugin.Name}] 使用了未声明的权限: {undeclared}"
                                + "（请在 [Plugin(Permissions = ...)] 中补上）");
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger?.Error($"创建插件失败 [{type.FullName}]: {ex.Message}");
                    }
                    finally
                    {
                        pluginServices?.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.Error($"加载插件失败 [{dllPath}]: {ex.Message}");
            }
        }
    }

    /// <summary>初始化所有插件（单个插件初始化失败不影响其余）</summary>
    public async Task InitializeAllAsync(IPluginHost host)
    {
        foreach (var loaded in LoadedPlugins)
        {
            try
            {
                if (loaded.Plugin is IPluginLoggerAware loggerAware)
                    loggerAware.SetLogger(host.Logger.For(loaded.Plugin.GetType().Name));

                var initWatch = System.Diagnostics.Stopwatch.StartNew();
                await loaded.Plugin.InitializeAsync(host);
                initWatch.Stop();

                loaded.InitMs = initWatch.Elapsed.TotalMilliseconds;
                loaded.Error = null;
            }
            catch (MissingMethodException ex)
            {
                // 插件编译时用的 SDK 和当前宿主不一致：报清楚，别让用户只看到 "Method not found"
                loaded.Error = "SDK 版本不匹配";
                _logger?.Error(
                    $"初始化插件失败 [{loaded.Name}]：插件与宿主 SDK 版本不匹配，请用当前 SDK 重新编译插件（{ex.Message}）", ex);
            }
            catch (TypeLoadException ex)
            {
                loaded.Error = "类型/程序集不一致";
                _logger?.Error(
                    $"初始化插件失败 [{loaded.Name}]：插件依赖的类型/程序集与宿主不一致（{ex.Message}）", ex);
            }
            catch (Exception ex)
            {
                loaded.Error = ex.Message;
                _logger?.Error($"初始化插件失败 [{loaded.Name}]: {ex.Message}");
            }
        }
    }

    /// <summary>清理所有插件（应用退出时调用）</summary>
    public async Task CleanupAllAsync()
    {
        foreach (var loaded in LoadedPlugins)
        {
            await loaded.CleanupAsync();
        }
    }

    /// <summary>
    /// 热重载：清理并卸载全部插件后，重新扫描目录并初始化。
    /// </summary>
    /// <param name="host">插件宿主（若实现 <see cref="IPluginStateResetter"/> 则一并重置宿主状态）</param>
    /// <param name="directory">插件目录（重新扫描）</param>
    public async Task ReloadAllAsync(IPluginHost host, string directory)
    {
        List<LoadedPlugin> oldPlugins;
        lock (_lock)
        {
            oldPlugins = _plugins.ToList();
            _plugins.Clear();
        }

        // 1) 逐个清理旧插件并注销其注册的事件（避免事件池残留导致"重复注册"冲突提示）
        foreach (var loaded in oldPlugins)
        {
            await loaded.CleanupAsync();
            host.Events.UnregisterAll(loaded.Name);
            _logger?.Info($"已清理插件 [{loaded.Name}]");
        }

        // 2) 重置宿主残留状态（动作列表、激活态、会话等）
        if (host is IPluginStateResetter resetter)
        {
            resetter.ResetPluginState();
        }

        // 3) 等待旧程序集卸载完成（释放 dll 文件锁，供新版文件替换）
        foreach (var loaded in oldPlugins)
        {
            if (!loaded.UnloadAndWait())
            {
                _logger?.Warn($"警告：插件 [{loaded.Name}] 程序集未在超时内卸载，可能有引用泄漏");
            }
        }

        // 4) 重新扫描加载并初始化
        LoadFromDirectory(directory);
        await InitializeAllAsync(host);
        _logger?.Info($"热重载完成，共加载 {LoadedPlugins.Count} 个插件");
    }
}
