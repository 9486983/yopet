namespace yopet.Sdk;

/// <summary>工具栏按钮类型</summary>
public enum ListToolbarActionType
{
    /// <summary>普通按钮</summary>
    Button,
    /// <summary>下拉菜单按钮</summary>
    Dropdown,

    /// <summary>内联输入：点击后在弹窗内部展开输入栏，不另开窗口</summary>
    InlineInput,
}

/// <summary>
/// 工具栏的内联输入栏（<see cref="ListToolbarActionType.InlineInput"/> 使用）：
/// 点击工具栏按钮后在弹窗内部展开输入框，确认后把输入值交给 <see cref="Submit"/>，取消则收起。
/// </summary>
public class ListInlineInput
{
    /// <summary>输入框标签（显示在输入框上方）</summary>
    public string Label { get; set; } = "";

    /// <summary>输入框占位文字</summary>
    public string Placeholder { get; set; } = "";

    /// <summary>确认回调，参数为用户输入（已去掉首尾空白，且保证非空）</summary>
    public Func<string, Task>? Submit { get; set; }
}

/// <summary>列表工具栏动作定义</summary>
public class ListToolbarAction
{
    /// <summary>按钮文字</summary>
    public string Label { get; set; } = "";

    /// <summary>按钮 Emoji 图标</summary>
    public string Emoji { get; set; } = "";

    /// <summary>按钮类型</summary>
    public ListToolbarActionType Type { get; set; } = ListToolbarActionType.Button;

    /// <summary>是否使用主按钮样式（Button 类型使用）</summary>
    public bool IsPrimary { get; set; }

    /// <summary>点击回调（Button 类型使用）</summary>
    public Func<Task>? Callback { get; set; }

    /// <summary>下拉子项（Dropdown 类型使用）</summary>
    public List<ListToolbarAction>? Children { get; set; }

    /// <summary>内联输入定义（InlineInput 类型使用；Submit 为空时退化为普通按钮）</summary>
    public ListInlineInput? InlineInput { get; set; }
}
