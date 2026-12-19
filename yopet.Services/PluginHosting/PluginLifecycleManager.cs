using System.Diagnostics;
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
///   - 热重载的所有等待都是异步/非阻塞的，调用方放到后台线程执行即可保证 UI 不卡；
///   - 同一时间只允许一个热重载在跑，重复触发直接忽略；
///   - 线程安全：插件集合以锁保护，公开只读快照。
/// </summary>
public sealed class PluginLifecycleManager
{
    /// <summary>刷新时等待旧程序集卸载的总时间预算（毫秒）。超时不再阻塞刷新，只记录泄漏告警。</summary>
    private const int UnloadBudgetMs = 1200;

    /// <summary>后台轮询程序集是否卸载完成的间隔（毫秒）。</summary>
    private const int UnloadPollIntervalMs = 40;

    /// <summary>热重载互斥闸门：并发触发时后来的请求直接返回，不互相清掉对方刚加载的插件。</summary>
    private readonly SemaphoreSlim _reloadGate = new(1, 1);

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

                // 权限审计按 dll 只读一次元数据（之前在同一 dll 的每个插件类型上重复读）
                var detected = PluginPermissionPolicy.Off == PermissionPolicy
                    ? PluginPermissions.None
                    : PluginPermissionAudit.Detect(dllPath);

                var loadedInAssembly = 0;

                foreach (var type in assembly.GetTypes())
                {
                    if (!typeof(IPlugin).IsAssignableFrom(type) || type.IsAbstract || !type.IsClass)
                        continue;

                    // 平台准入：声明不支持当前运行平台的插件不实例化、不加载
                    var pluginAttribute = type.GetCustomAttribute<PluginAttribute>();
                    var supportedPlatforms = pluginAttribute?.SupportedPlatforms ?? PluginPlatforms.All;
                    if (!supportedPlatforms.SupportsCurrent())
                    {
                        var displayName = pluginAttribute?.Name ?? type.Name;
                        var platformReason =
                            $"不支持当前平台（声明: {supportedPlatforms.ToDisplayString()}，当前: {PluginPlatformsExtensions.Current.ToDisplayString()}）";
                        _logger?.Warn($"跳过插件 [{displayName}]：{platformReason}");
                        lock (_lock)
                            _rejected.Add((displayName, Path.GetFileName(dllPath), platformReason));
                        continue;
                    }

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
                        var loadWatch = Stopwatch.StartNew();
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

                        var declared = pluginAttribute?.Permissions ?? PluginPermissions.None;

                        // 元数据核验：读 dll 引用到的外部能力（不进沙箱，但能把「偷偷用」变成可判定的事）
                        var undeclared = PluginPermissionPolicy.Off == PermissionPolicy
                            ? PluginPermissions.None
                            : PluginPermissionAudit.FindUndeclared(declared, detected);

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
                            continue;
                        }

                        lock (_lock)
                        {
                            _plugins.Add(new LoadedPlugin(plugin, dllPath, context, pluginServices)
                            {
                                LoadMs = loadWatch.Elapsed.TotalMilliseconds,
                                UndeclaredPermissions = undeclared,
                            });
                            loadedInAssembly++;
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

                // 整个 dll 没有任何插件被接受（平台不匹配 / 权限拒绝 / 构造失败）时回收 ALC
                if (loadedInAssembly == 0)
                    context.Unload();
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

                // 声明式 MCP Action：扫描 [McpAction] 方法并自动注册进统一目录
                foreach (var action in AttributedActionScanner.Discover(loaded.Plugin))
                    host.RegisterAction(action);

                var initWatch = Stopwatch.StartNew();
                await loaded.Plugin.InitializeAsync(host).ConfigureAwait(false);
                initWatch.Stop();

                loaded.InitMs = initWatch.Elapsed.TotalMilliseconds;
                loaded.Error = null;

                if (initWatch.ElapsedMilliseconds >= 300)
                    _logger?.Info($"插件 [{loaded.Name}] 初始化耗时 {initWatch.ElapsedMilliseconds} ms");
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
            await loaded.CleanupAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 热重载：清理并卸载全部插件后，重新扫描目录并初始化。
    ///
    /// 整个流程不含同步阻塞等待（卸载检测改为后台异步轮询 + 时间预算），
    /// 调用方用 <c>Task.Run</c> 放到后台线程执行即可避免宠物窗口卡死。
    /// </summary>
    /// <param name="host">插件宿主（若实现 <see cref="IPluginStateResetter"/> 则一并重置宿主状态）</param>
    /// <param name="directory">插件目录（重新扫描）</param>
    public async Task ReloadAllAsync(IPluginHost host, string directory)
    {
        // 并发保护：重复点击/多处触发时后来的直接忽略，避免两次重载互相踩踏
        if (!await _reloadGate.WaitAsync(0).ConfigureAwait(false))
        {
            _logger?.Warn("已有插件刷新正在进行中，忽略本次重复请求");
            return;
        }

        try
        {
            var totalWatch = Stopwatch.StartNew();

            List<LoadedPlugin> oldPlugins;
            lock (_lock)
            {
                oldPlugins = _plugins.ToList();
                _plugins.Clear();
                _rejected.Clear();
            }

            _logger?.Info($"开始热重载：清理 {oldPlugins.Count} 个旧插件…");

            // 1) 逐个清理旧插件并注销其注册的事件（避免事件池残留导致"重复注册"冲突提示）
            var phaseWatch = Stopwatch.StartNew();
            foreach (var loaded in oldPlugins)
            {
                await loaded.CleanupAsync().ConfigureAwait(false);
                host.Events.UnregisterAll(loaded.Name);
                _logger?.Info($"已清理插件 [{loaded.Name}]");
            }
            var cleanupMs = phaseWatch.ElapsedMilliseconds;

            // 2) 重置宿主残留状态（动作列表、激活态、会话等）
            if (host is IPluginStateResetter resetter)
            {
                resetter.ResetPluginState();
            }

            // 3) 发起全部卸载，再统一短暂等待：共享一份时间预算，超时的记为泄漏告警继续往下走
            phaseWatch.Restart();
            foreach (var loaded in oldPlugins)
                loaded.BeginUnload();

            await WaitForUnloadAsync(oldPlugins).ConfigureAwait(false);
            var unloadMs = phaseWatch.ElapsedMilliseconds;

            var leaked = oldPlugins
                .Where(p => !p.IsUnloaded)
                .Select(p => p.Name)
                .ToList();
            if (leaked.Count > 0)
            {
                _logger?.Warn(
                    $"警告：{leaked.Count} 个插件程序集未在 {UnloadBudgetMs} ms 内卸载，可能有引用泄漏：{string.Join("、", leaked)}");
            }

            // 4) 重新扫描加载并初始化
            phaseWatch.Restart();
            LoadFromDirectory(directory);
            var loadMs = phaseWatch.ElapsedMilliseconds;

            phaseWatch.Restart();
            await InitializeAllAsync(host).ConfigureAwait(false);
            var initMs = phaseWatch.ElapsedMilliseconds;

            _logger?.Info(
                $"热重载完成，共加载 {LoadedPlugins.Count} 个插件" +
                $"（清理 {cleanupMs} ms / 卸载 {unloadMs} ms / 加载 {loadMs} ms / 初始化 {initMs} ms / 总计 {totalWatch.ElapsedMilliseconds} ms）");
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    /// <summary>
    /// 批量等待旧程序集卸载完成。异步轮询 + 有限次强制回收，全部在后台线程执行，
    /// 共享 <see cref="UnloadBudgetMs"/> 预算：一个插件泄漏不会把后面的插件逐个拖满超时。
    /// </summary>
    private static async Task WaitForUnloadAsync(IReadOnlyList<LoadedPlugin> plugins)
    {
        if (plugins.Count == 0 || plugins.All(p => p.IsUnloaded)) return;

        var watch = Stopwatch.StartNew();

        // 标准卸载节奏：强制回收 → 等终结器 → 再回收一次（释放 collectible ALC 的句柄）
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // 之后只在中途补两次回收，避免在预算内反复 full GC 造成全进程停顿
        int[] extraCollectAtMs = [250, 700];
        var nextCollect = 0;

        while (watch.ElapsedMilliseconds < UnloadBudgetMs && plugins.Any(p => !p.IsUnloaded))
        {
            await Task.Delay(UnloadPollIntervalMs).ConfigureAwait(false);

            if (nextCollect < extraCollectAtMs.Length
                && watch.ElapsedMilliseconds >= extraCollectAtMs[nextCollect])
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                nextCollect++;
            }
        }
    }
}
