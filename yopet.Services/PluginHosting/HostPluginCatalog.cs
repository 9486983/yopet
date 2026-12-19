using System.Text.Json;
using yopet.Core.Interfaces;
using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 统一插件目录与 Action 调用 —— 聚合 <see cref="HostActionStore"/> 的已注册动作与
/// <see cref="PluginLoader"/> 的加载快照，对外提供 IPluginCatalog（供 MCP / Agent / 其它插件经 DI 取用）。
/// </summary>
internal sealed class HostPluginCatalog : IPluginCatalog
{
    private readonly HostActionStore _actions;
    private readonly Func<IReadOnlyList<LoadedPlugin>> _loadedPlugins;
    private readonly Func<IReadOnlyList<(string Name, string Dll, string Reason)>> _rejectedPlugins;
    private readonly IPluginLogger _logger;
    private readonly IDispatcherService _dispatcher;

    public HostPluginCatalog(
        HostActionStore actions,
        Func<IReadOnlyList<LoadedPlugin>> loadedPlugins,
        Func<IReadOnlyList<(string Name, string Dll, string Reason)>> rejectedPlugins,
        IPluginLogger logger,
        IDispatcherService dispatcher)
    {
        _actions = actions;
        _loadedPlugins = loadedPlugins;
        _rejectedPlugins = rejectedPlugins;
        _logger = logger;
        _dispatcher = dispatcher;
    }
    // ── 统一插件目录与 Action 调用（IPluginCatalog） ──

    public IReadOnlyList<PluginDescriptor> GetPlugins()
    {
        var registered = _actions.RegisteredActions;
        var plugins = new List<PluginDescriptor>();

        foreach (var loaded in _loadedPlugins())
        {
            try
            {
                var plugin = loaded.Plugin;
                var id = GetPluginId(plugin);
                var actionCount = registered.Count(item =>
                    string.Equals(item.OwnerAssembly, id, StringComparison.OrdinalIgnoreCase));
                plugins.Add(new PluginDescriptor(
                    id, plugin.Name, plugin.Version, plugin.Description,
                    loaded.Error is null, loaded.Error, actionCount));
            }
            catch
            {
                // 卸载过程中的插件不再可访问
            }
        }

        foreach (var rejected in _rejectedPlugins())
        {
            plugins.Add(new PluginDescriptor(
                "rejected:" + rejected.Name, rejected.Name, "", "",
                false, $"未加载：{rejected.Reason}", 0));
        }

        return plugins;
    }

    public IReadOnlyList<PluginActionDescriptor> GetActions(string? plugin = null)
    {
        var registered = _actions.RegisteredActions;
        if (registered.Count == 0) return [];

        var descriptors = GetPlugins();
        HashSet<string>? allowedIds = null;
        if (!string.IsNullOrWhiteSpace(plugin))
        {
            var query = plugin.Trim();
            var matched = descriptors
                .Where(item => item.Id.Equals(query, StringComparison.OrdinalIgnoreCase)
                               || item.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matched.Count == 0) return [];
            allowedIds = matched.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        var result = new List<PluginActionDescriptor>();
        foreach (var item in registered)
        {
            if (allowedIds != null && !allowedIds.Contains(item.OwnerAssembly))
                continue;

            var ownerName = descriptors
                .FirstOrDefault(descriptor =>
                    descriptor.Id.Equals(item.OwnerAssembly, StringComparison.OrdinalIgnoreCase))?.Name
                ?? (string.IsNullOrWhiteSpace(item.OwnerAssembly) ? "unknown" : item.OwnerAssembly);

            result.Add(ToActionDescriptor(item, ownerName));
        }

        return result;
    }

    public async Task<PluginActionResult> InvokeActionAsync(
        string action,
        string? plugin = null,
        IReadOnlyDictionary<string, string?>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(action))
            return new PluginActionResult(false, "action 不能为空");

        if (cancellationToken.IsCancellationRequested)
            return new PluginActionResult(false, "已取消");

        var resolved = ResolveRegisteredAction(action.Trim(), plugin);
        if (resolved.Error is not null)
            return new PluginActionResult(false, resolved.Error);

        var registered = resolved.Action!;
        var args = arguments ?? EmptyArguments;

        async Task<PluginActionResult> RunCoreAsync()
        {
            try
            {
                if (registered.Action.InvokeCallback is { } invoke)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var message = await invoke(args);
                    return new PluginActionResult(true,
                        string.IsNullOrWhiteSpace(message) ? $"已调用动作 {registered.Action.Name}" : message);
                }

                if (registered.Action.Target == ActionTarget.RadialMenu
                    && registered.Action.FileCallback is { } fileCallback)
                {
                    var files = ParseFileArguments(args);
                    if (files.Length == 0)
                        return new PluginActionResult(false, "缺少有效参数 files（文件路径列表：换行/分号分隔或 JSON 数组）");

                    await fileCallback(files);
                    return new PluginActionResult(true,
                        $"已调用文件动作 {registered.Action.Name}（{files.Length} 个文件）");
                }

                if (registered.Action.Callback is { } callback)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await callback();
                    return new PluginActionResult(true, $"已调用动作 {registered.Action.Name}");
                }

                return new PluginActionResult(false, $"动作 {registered.Action.Name} 未提供可调用回调");
            }
            catch (OperationCanceledException)
            {
                return new PluginActionResult(false, "已取消");
            }
            catch (Exception ex)
            {
                return new PluginActionResult(false, ex.Message);
            }
        }

        try
        {
            var actionId = ActionId(registered.Action);
            PluginActionResult result;
            if (registered.Action.Target == ActionTarget.Api)
            {
                result = await RunCoreAsync();
            }
            else
            {
                var task = _dispatcher.InvokeAsync(RunCoreAsync);
                result = cancellationToken.CanBeCanceled
                    ? await task.WaitAsync(cancellationToken)
                    : await task;
            }

            _logger.Info($"[插件目录] 调用 {registered.OwnerAssembly}/{actionId} -> "
                        + (result.Ok ? "成功" : $"失败: {result.Message}"));
            return result;
        }
        catch (OperationCanceledException)
        {
            return new PluginActionResult(false, "已取消");
        }
        catch (Exception ex)
        {
            return new PluginActionResult(false, ex.Message);
        }
    }

    private (HostActionStore.RegisteredAction? Action, string? Error) ResolveRegisteredAction(
        string action, string? plugin)
    {
        var registered = _actions.RegisteredActions;
        if (registered.Count == 0)
            return (null, "当前没有插件注册任何 Action");

        var descriptors = GetPlugins();
        HashSet<string>? ownerIds = null;
        if (!string.IsNullOrWhiteSpace(plugin))
        {
            var query = plugin.Trim();
            var matchedPlugins = descriptors
                .Where(item => item.Id.Equals(query, StringComparison.OrdinalIgnoreCase)
                               || item.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matchedPlugins.Count == 0)
            {
                var availablePlugins = string.Join(", ",
                    descriptors.Where(item => item.IsHealthy).Select(item => $"{item.Name}({item.Id})"));
                return (null, $"未找到插件「{query}」。可用插件: {availablePlugins}");
            }

            ownerIds = matchedPlugins.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        var matches = registered
            .Where(item => (ownerIds == null || ownerIds.Contains(item.OwnerAssembly))
                           && ActionMatches(item.Action, action))
            .ToList();

        if (matches.Count == 0)
        {
            var availableActions = string.Join(", ", registered
                .Where(item => ownerIds == null || ownerIds.Contains(item.OwnerAssembly))
                .Select(item => ActionId(item.Action))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(40));
            return (null, $"未找到动作「{action}」"
                          + (string.IsNullOrWhiteSpace(plugin) ? "" : $"（插件 {plugin}）")
                          + $"。可用动作: {availableActions}");
        }

        if (matches.Count > 1)
        {
            var candidates = string.Join(", ", matches.Select(item =>
                $"{item.OwnerAssembly}/{ActionId(item.Action)}"));
            return (null, $"动作「{action}」匹配到多个实现，请指定 plugin: {candidates}");
        }

        return (matches[0], null);
    }

    private static PluginActionDescriptor ToActionDescriptor(
        HostActionStore.RegisteredAction registered, string pluginName)
    {
        var action = registered.Action;
        var parameters = action.Parameters?.ToArray() ?? [];
        if (action.Target == ActionTarget.RadialMenu
            && !parameters.Any(parameter => parameter.Name.Equals("files", StringComparison.OrdinalIgnoreCase)))
        {
            parameters = [.. parameters, new PluginActionParameter(
                "files", "string", "文件路径列表：换行/分号分隔，或 JSON 字符串数组", Required: true)];
        }

        var target = action.Target switch
        {
            ActionTarget.ContextMenu => "context_menu",
            ActionTarget.RadialMenu => "radial_menu",
            ActionTarget.Api => "api",
            _ => action.Target.ToString().ToLowerInvariant(),
        };

        return new PluginActionDescriptor(
            registered.OwnerAssembly,
            pluginName,
            ActionId(action),
            action.Name,
            action.Description,
            target,
            action.Group,
            action.Emoji,
            action.InvokeCallback is not null || parameters.Length > 0,
            parameters);
    }

    private static bool ActionMatches(PluginAction action, string query) =>
        string.Equals(ActionId(action), query, StringComparison.OrdinalIgnoreCase)
        || string.Equals(action.Name, query, StringComparison.OrdinalIgnoreCase);

    private static string ActionId(PluginAction action) =>
        string.IsNullOrWhiteSpace(action.Key) ? action.Name : action.Key;

    private static string GetPluginId(IPlugin plugin) =>
        plugin.GetType().Assembly.GetName().Name ?? plugin.GetType().Name;

    private static string[] ParseFileArguments(IReadOnlyDictionary<string, string?> arguments)
    {
        if (!arguments.TryGetValue("files", out var raw) || string.IsNullOrWhiteSpace(raw))
            return [];

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<string[]>(trimmed);
                if (parsed is not null)
                    return parsed.Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
            }
            catch (JsonException)
            {
                // 不是合法 JSON 数组则退回分隔符解析
            }
        }

        return trimmed.Split(['\n', '\r', ';', '|'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static readonly IReadOnlyDictionary<string, string?> EmptyArguments =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
}
