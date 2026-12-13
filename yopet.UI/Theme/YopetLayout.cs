namespace yopet.UI.Theme;

/// <summary>
/// 全局弹窗尺寸。**页面不要再各写各的宽度** —— 一个 App 里的弹窗宽度只有这一个来源。
/// 需要更窄/更宽的页面实现 <c>IDialogPage.PreferredWidth</c> 覆盖。
/// </summary>
public static class YopetLayout
{
    /// <summary>弹窗默认宽度（DIP）。与 Agent Hooks 页一致（它自己写的是 300）。</summary>
    public const double DialogWidth = 300;

    /// <summary>低于这个宽度就不像弹窗了，尺寸算错时用它兜底。</summary>
    public const double DialogMinWidth = 340;

    /// <summary>主题色卡这一档的最小可读宽度（6 个并排所需的宽度由它算）。</summary>
    public const double SwatchMinWidth = 46;

    /// <summary>控件之间的统一间距。</summary>
    public const double Gap = 8;
}
