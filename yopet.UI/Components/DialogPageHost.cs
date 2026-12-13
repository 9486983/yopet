using Avalonia.Controls;
using Avalonia.VisualTree;

namespace yopet.UI.Components;

/// <summary>
/// 插件页面的统一外壳。
///
/// 页面如果自带 <see cref="YopetDialogCard"/>（额度看板、钩子、自动化中心都是这种），原样返回；
/// 没带的（例如自己画了标题栏的老页面）由宿主在这里包一层，
/// 这样「标题行 / 右上角操作区 / 关闭按钮对齐」全局只有一份实现，页面不用各自微调。
/// </summary>
public static class DialogPageHost
{
    public static Control Prepare(Control view, string? title)
    {
        if (view is YopetDialogCard) return view;

        // UserControl 的 Content 就是卡片时也认为页面已经自带外壳
        if (view is ContentControl { Content: YopetDialogCard }) return view;

        // 内容树里已经有一张铺满的卡片（例如页面根是 Grid 再套卡片）时不再包
        if (view.GetVisualDescendants().OfType<YopetDialogCard>().Any()) return view;

        var card = new YopetDialogCard
        {
            Compact = true,
            Title = string.IsNullOrWhiteSpace(title) ? "" : title,
            Body = view,
        };

        if (view is Control { Width: > 0 and var width }) card.Width = width;
        return card;
    }
}
