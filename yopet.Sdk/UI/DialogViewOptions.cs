namespace yopet.Sdk;

public sealed class DialogViewOptions
{
    public bool ShowClose { get; init; } = true;

    public Func<double>? BottomInset { get; init; }

    /// <summary>
    /// true：不另开窗口，把 <see cref="IDialogView.View"/> 直接嵌进宠物气泡里显示（气泡会为内容让位并变宽）；
    /// 适合审批确认这类轻量、需要贴近宠物的交互。ShowClose / BottomInset 此时不生效。
    /// </summary>
    public bool InBubble { get; init; }
}
