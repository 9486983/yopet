using yopet.Core.Models;

namespace yopet.Sdk;

/// <summary>动作出现的位置</summary>
public enum ActionTarget
{
    /// <summary>右键菜单</summary>
    ContextMenu,
    /// <summary>文件拖放径向菜单</summary>
    RadialMenu,
    /// <summary>不显示在菜单中，供 Agent / MCP 统一目录调用（<see cref="IPluginCatalog"/>）</summary>
    Api,
}

/// <summary>Agent / MCP 调用插件 Action 时的参数描述（用于生成工具参数 schema 与文档）。</summary>
public sealed record PluginActionParameter(
    string Name,
    string Type = "string",
    string Description = "",
    bool Required = false,
    string? DefaultValue = null);

/// <summary>
/// 插件动作描述符 —— 插件通过此对象注册功能，取代零散的字符串参数。
/// </summary>
public class PluginAction
{
    /// <summary>显示名称（右键菜单项 / 径向菜单选项）</summary>
    public string Name { get; set; } = "";

    /// <summary>Emoji 图标</summary>
    public string Emoji { get; set; } = "";

    /// <summary>功能描述（鼠标悬停提示）</summary>
    public string Description { get; set; } = "";

    /// <summary>右键菜单分组名（只有 Target=ContextMenu 时生效）</summary>
    public string Group { get; set; } = "";

    /// <summary>
    /// 动态显示信息（语言切换即时刷新；为 null 时使用上面的静态字符串）。
    /// </summary>
    public LocalizedDisplay? Display { get; set; }

    /// <summary>出现位置</summary>
    public ActionTarget Target { get; set; } = ActionTarget.ContextMenu;

    /// <summary>文件扩展名过滤（只有 Target=RadialMenu 时生效，null/空=不过滤）</summary>
    /// <example>new[] { ".txt", ".md", ".csv" }</example>
    public string[]? FileExtensions { get; set; }

    /// <summary>接受的项目类型（只有 Target=RadialMenu 时生效）</summary>
    public ItemType AcceptType { get; set; } = ItemType.Both;

    /// <summary>右键菜单点击回调（Target=ContextMenu 时使用）</summary>
    public Func<Task>? Callback { get; set; }

    /// <summary>文件拖放回调（Target=RadialMenu 时使用，参数为文件路径数组）</summary>
    public Func<string[], Task>? FileCallback { get; set; }

    /// <summary>
    /// 稳定动作 ID（Key）；为空时使用 <see cref="Name"/>。
    /// 供 Agent / MCP 调用时不受界面语言切换影响，推荐显式填写。
    /// </summary>
    public string? Key { get; set; }

    /// <summary>
    /// 归属插件 ID（通常为插件程序集名）。为空时宿主按回调方法所在程序集自动推断；
    /// 由 Attribute 扫描 / 代码生成产生的动作应显式填写。
    /// </summary>
    public string? PluginId { get; set; }

    /// <summary>
    /// 可被 Agent / MCP 调用时接受的参数描述。为空表示无参数（或径向动作只接受 files）。
    /// </summary>
    public IReadOnlyList<PluginActionParameter>? Parameters { get; set; }

    /// <summary>
    /// 带参数的调用入口（Agent / MCP 或其它插件经 <see cref="IPluginCatalog"/> 调用）。
    /// 返回可读结果文本；抛出异常或返回空表示成功无附加信息，失败请抛异常。
    /// 未提供时：径向动作回退到 <see cref="FileCallback"/>，其余回退到 <see cref="Callback"/>。
    /// </summary>
    public Func<IReadOnlyDictionary<string, string?>, Task<string?>>? InvokeCallback { get; set; }

    /// <summary>是否可被设为默认拖放操作（激活后拖文件直接执行，不弹出菜单）</summary>
    public bool CanActivate { get; set; }
}
