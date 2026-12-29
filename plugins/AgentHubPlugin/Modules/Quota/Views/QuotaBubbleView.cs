using Avalonia.Controls;
using Avalonia.Layout;
using AiQuotaPlugin.Providers;

namespace AiQuotaPlugin.Views;

/// <summary>
/// 额度气泡的单一内容宿主：骨架屏与查询结果共用同一个控件实例。
/// 气泡宿主按「内容引用是否相同」判断刷新，因此加载完成只需原地替换内部内容，
/// 不会更换气泡内容引用，也就不会重播整条气泡的退场/入场动画。
/// </summary>
internal sealed class QuotaBubbleView : ContentControl
{
    private readonly Func<string, string> _t;

    public QuotaBubbleView(Func<string, string> t)
    {
        _t = t;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        Content = QuotaCardFactory.BuildBubbleSkeleton();
    }

    public void ShowSkeleton() => Content = QuotaCardFactory.BuildBubbleSkeleton();

    public void ShowCards(IReadOnlyList<QuotaCardData> cards) =>
        Content = QuotaCardFactory.BuildBubbleSummary(cards, _t);

    public void ShowMessage(string message) =>
        Content = QuotaCardFactory.BuildBubbleMessage(message);
}
