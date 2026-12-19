namespace yopet.Sdk;

/// <summary>
/// 声明式 MCP 动作 —— 标在插件方法上，宿主加载插件时自动扫描并暴露为可被 Agent / MCP 调用的 Action
/// （进入 <see cref="IPluginCatalog"/>，不出现在右键/径向菜单，无需手写 RegisterAction）。
///
/// 方法可以是实例/静态、同步/异步（返回 void / Task / Task&lt;string?&gt; 等）；参数按名称从 MCP arguments 绑定，
/// 返回的字符串会作为调用结果消息。支持 <see cref="McpParameterAttribute"/> 补充参数描述。
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class McpActionAttribute(string? key = null) : Attribute
{
    /// <summary>稳定动作 ID；为空时回退到方法名。</summary>
    public string? Key { get; set; } = key;

    /// <summary>显示名称（为空时回退到 Key / 方法名）。</summary>
    public string Name { get; set; } = "";

    /// <summary>动作说明（展示给 Agent，用于选择正确工具）。</summary>
    public string Description { get; set; } = "";

    /// <summary>可选 Emoji 图标。</summary>
    public string Emoji { get; set; } = "";
}

/// <summary>为 <see cref="McpActionAttribute"/> 方法的参数补充描述 / 别名（可选）。</summary>
[AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
public sealed class McpParameterAttribute(string description) : Attribute
{
    public string Description { get; } = description;
}
