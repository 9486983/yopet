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

    /// <summary>弹窗里内容列表的高度（设置中心、自动化中心共用，避免各页高度不一）。</summary>
    public const double DialogBodyHeight = 250;

    /// <summary>下拉框展开后的最大高度，超出的列表改为内部滚动。</summary>
    public const double DropDownMaxHeight = 260;

    /// <summary>低于这个宽度就不像弹窗了，尺寸算错时用它兜底。</summary>
    public const double DialogMinWidth = 340;

    /// <summary>主题色卡这一档的最小可读宽度（6 个并排所需的宽度由它算）。</summary>
    public const double SwatchMinWidth = 46;

    /// <summary>控件之间的统一间距。</summary>
    public const double Gap = 8;

    /// <summary>弹窗里文本框/下拉框的高度（Arc 默认 40+，弹窗里偏大）。</summary>
    public const double FieldHeight = 34;

    /// <summary>弹窗里表单控件的字号（Arc 默认 14）。</summary>
    public const double FieldTextSize = 13;
}
