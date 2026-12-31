namespace yopet.Sdk;

/// <summary>列表弹窗配置 —— 插件通过此对象定义列表的数据、列、工具栏</summary>
public class ListDialogConfig
{
    /// <summary>布局模式：Table（默认）或 CardGrid</summary>
    public ListDialogLayoutMode LayoutMode { get; set; } = ListDialogLayoutMode.Table;

    /// <summary>弹窗标题</summary>
    public string Title { get; set; } = "";

    /// <summary>标题前的 Emoji 图标</summary>
    public string? Emoji { get; set; }

    /// <summary>弹窗宽度（默认 320，和额度看板 / 钩子页同一档）。</summary>
    public double Width { get; set; } = 320;

    /// <summary>空状态标题；留空使用通用文案。</summary>
    public string EmptyTitle { get; set; } = "";

    /// <summary>空状态说明；留空使用通用文案。可在这里告诉用户下一步做什么。</summary>
    public string EmptyDescription { get; set; } = "";

    /// <summary>静态数据源（行数据列表，每行为键值对字典）</summary>
    public List<Dictionary<string, string>>? Items { get; set; }

    /// <summary>
    /// 加载时是否显示骨架占位（默认 false）。
    /// 只有走网络 / 磁盘等慢 IO 的数据源才需要打开；内存里的数据秒回，铺骨架反而闪。
    /// </summary>
    public bool ShowSkeleton { get; set; }

    /// <summary>异步数据源回调（与 Items 互斥，优先级更高）</summary>
    public Func<Task<List<Dictionary<string, string>>>>? DataSource { get; set; }

    /// <summary>列定义（Table 模式必填；CardGrid 模式使用第一列 Key 作卡片文字标签）</summary>
    public List<ListColumn> Columns { get; set; } = new();

    /// <summary>工具栏按钮列表</summary>
    public List<ListToolbarAction> ToolbarActions { get; set; } = new();

    // ── CardGrid 模式属性 ──

    /// <summary>卡片文字标签的 Key（默认取 Columns[0].Key）</summary>
    public string CardTextKey { get; set; } = "";

    /// <summary>无图片时的回退 Emoji</summary>
    public string CardFallbackEmoji { get; set; } = "📄";

    /// <summary>
    /// 返回每张卡片封面图片的路径。每行调用一次。
    /// 返回 null/空 = 显示回退 Emoji。
    /// </summary>
    public Func<Dictionary<string, string>, string?>? CardImageProvider { get; set; }

    /// <summary>
    /// 卡片左键点击回调。返回 true → 关闭弹窗并返回该行数据；
    /// 返回 false → 保持弹窗打开（右键点击不会触发这里）。
    /// 未设置时，点击卡片自动关闭弹窗。
    /// </summary>
    public Func<Dictionary<string, string>, Task<bool>>? OnCardClick { get; set; }

    /// <summary>
    /// 卡片右键菜单项提供者（CardGrid 模式生效）。每行调用一次；
    /// 返回 null 或空集合则该卡片没有右键菜单。
    /// </summary>
    public Func<Dictionary<string, string>, IEnumerable<ListCardMenuAction>>? CardMenuProvider { get; set; }

    /// <summary>数据变更时触发，列表弹窗订阅后自动刷新</summary>
    public event EventHandler? DataChanged;

    /// <summary>通知列表弹窗数据已变更（可从任意线程调用）</summary>
    public void NotifyDataChanged() => DataChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>卡片右键菜单项 —— CardGrid 模式下右键卡片时弹出</summary>
public class ListCardMenuAction
{
    /// <summary>菜单文字</summary>
    public string Label { get; set; } = "";

    /// <summary>菜单 Emoji 图标</summary>
    public string Emoji { get; set; } = "";

    /// <summary>危险操作（红字高亮，如卸载 / 删除）</summary>
    public bool Danger { get; set; }

    /// <summary>点击回调，参数为当前行数据</summary>
    public Func<Dictionary<string, string>, Task>? Callback { get; set; }
}
