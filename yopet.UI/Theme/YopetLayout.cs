namespace yopet.UI.Theme;

/// <summary>
/// 全局弹窗尺寸。**页面不要再各写各的宽度** —— 一个 App 里的弹窗宽度只有这一个来源。
/// 需要更窄/更宽的页面实现 <c>IDialogPage.PreferredWidth</c> 覆盖。
/// </summary>
public static class YopetLayout
{
    /// <summary>弹窗默认宽度（DIP）。与 Agent Hooks 页一致（它自己写的是 300）。</summary>
    public const double DialogWidth = 300;

    /// <summary>设置类弹窗的固定高度（DIP）。够放下选择器 + 6~7 行字段，下拉框展开也不会超出窗口。</summary>
    public const double DialogHeight = 420;

    /// <summary>下拉框展开后的最大高度，超出的列表改为内部滚动。</summary>
    public const double DropDownMaxHeight = 260;

    /// <summary>低于这个宽度就不像弹窗了，尺寸算错时用它兜底。</summary>
    public const double DialogMinWidth = 340;

    /// <summary>主题色卡这一档的最小可读宽度（6 个并排所需的宽度由它算）。</summary>
    public const double SwatchMinWidth = 46;

    /// <summary>控件之间的统一间距。</summary>
    public const double Gap = 8;

    /// <summary>
    /// 弹窗内容整体的缩放系数。Arc 的文本框/下拉框本身是给全屏页面设计的尺寸，
    /// 放进 300 宽的弹窗里偏大，这里统一等比缩小（字号、控件高度、内边距一起缩）。
    /// 只缩内容，不缩标题行和关闭按钮 —— 那两样要和其它页面保持一致。
    /// </summary>
    public const double DialogContentScale = 0.85;
}
