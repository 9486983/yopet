namespace yopet.Sdk;

/// <summary>已加载插件的统一目录视图（供 Agent / MCP 与其它插件查询）。</summary>
public sealed record PluginDescriptor(
    string Id,
    string Name,
    string Version,
    string Description,
    bool IsHealthy,
    string? Error,
    int ActionCount);

/// <summary>插件 Action 的统一描述（包含来源插件、稳定 ID、出现位置与参数 schema）。</summary>
public sealed record PluginActionDescriptor(
    string PluginId,
    string PluginName,
    string Id,
    string Name,
    string Description,
    string Target,
    string Group,
    string Emoji,
    bool AcceptsArguments,
    IReadOnlyList<PluginActionParameter> Parameters);

/// <summary>调用插件 Action 的结果。</summary>
public sealed record PluginActionResult(bool Ok, string Message);

/// <summary>
/// 插件统一目录与动作调用服务 —— 宿主以单例 DI 服务提供，插件可通过构造函数注入，
/// MCP 等统一入口无需知道具体插件实现即可列出所有插件并调用其全部 Action。
/// </summary>
public interface IPluginCatalog
{
    /// <summary>当前已加载（以及被拒绝加载）的插件列表快照。</summary>
    IReadOnlyList<PluginDescriptor> GetPlugins();

    /// <summary>
    /// 全部插件 Action 快照；<paramref name="plugin"/> 可传插件 ID 或显示名称做过滤，null/空返回全部。
    /// </summary>
    IReadOnlyList<PluginActionDescriptor> GetActions(string? plugin = null);

    /// <summary>
    /// 调用插件 Action。匹配顺序：先按插件（ID/名称，可为 null 表示全局唯一匹配）再按动作 ID/名称匹配；
    /// 参数按 <see cref="PluginAction.Parameters"/> 传入（字符串字典，调用方负责把数字/布尔转字符串）。
    /// </summary>
    Task<PluginActionResult> InvokeActionAsync(
        string action,
        string? plugin = null,
        IReadOnlyDictionary<string, string?>? arguments = null,
        CancellationToken cancellationToken = default);
}
