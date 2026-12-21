namespace yopet.Sdk;

/// <summary>弹窗的呈现位置。</summary>
public enum DialogPresentation
{
    /// <summary>默认：在宠物旁边开一个独立弹窗（可由 dialog.Options.ShowClose / BottomInset 控制）。</summary>
    Window,

    /// <summary>嵌进宠物气泡里显示（气泡会为内容让位并保持原宽度；ShowClose / BottomInset 不生效）。</summary>
    Bubble,
}

public sealed class DialogViewOptions
{
    public bool ShowClose { get; init; } = true;

    public Func<double>? BottomInset { get; init; }

    /// <summary>显示位置；审批确认这类轻量交互建议用 <see cref="DialogPresentation.Bubble"/>。</summary>
    public DialogPresentation Presentation { get; init; } = DialogPresentation.Window;

    /// <summary>
    /// 选择 <see cref="DialogPresentation.Bubble"/> 时显示在气泡原生标题行的标题（例如 Agent 名）；
    /// 为空则不显示标题行。标题行沿用气泡自身样式，视图里不要再画一遍标题。
    /// </summary>
    public string? BubbleTitle { get; init; }
}
