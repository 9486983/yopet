using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using TKCode.Arc.Icons.Lucide;

namespace yopet.UI.Components;

/// <summary>
/// 页面想复用宿主外壳、但仍需要贡献「标题行图标 / 底部操作」时实现它。
/// 这样外壳（圆角、内边距、关闭按钮、标题排版）全局只有一份实现，页面不再各自搭卡片。
/// </summary>
public interface IDialogPage
{
    /// <summary>底部操作区（保存/取消等）；null 表示不需要。</summary>
    Control? Actions { get; }

    /// <summary>标题行左侧图标；null 表示不显示。</summary>
    LucideIconKind? Icon { get; }

    /// <summary>
    /// 期望的窗口宽度。**不要靠"未挂载时测量内容"来决定宽度** —— 控件还没有主题/模板时
    /// 量出来接近 0（实测卡片会被算成 108 宽），窗口就变得极窄、内容被裁。
    /// </summary>
    double? PreferredWidth => yopet.UI.Theme.YopetLayout.DialogWidth;

    /// <summary>固定高度；null = 随内容（大多数弹窗应该留空）。</summary>
    double? PreferredHeight => null;
}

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
        if (view is YopetDialogCard ownCard)
        {
            ScaleContent(ownCard);
            return view;
        }

        // UserControl 的 Content 就是卡片时也认为页面已经自带外壳
        if (view is ContentControl { Content: YopetDialogCard wrapped })
        {
            ScaleContent(wrapped);
            return view;
        }

        // 内容树里已经有一张卡片（例如页面根是 UserControl 再套卡片）时不再包。
        // 注意必须走**逻辑树**：新构造的页面还没进可视树，GetVisualDescendants() 是空的，
        // 用可视树判断会把已经带外壳的页面再包一层，结果套娃——多一层内边距 + 双层 MaxHeight，
        // 实测表现为窗口很窄、内容被裁、布局卡住。
        var existingCard = view.GetLogicalDescendants().OfType<YopetDialogCard>().FirstOrDefault();
        if (existingCard is not null)
        {
            ScaleContent(existingCard);
            return view;
        }

        var card = new YopetDialogCard
        {
            Compact = true,
            Title = string.IsNullOrWhiteSpace(title) ? "" : title,
            Body = view,
        };

        // 页面自带的底部操作/标题图标交回给外壳，避免每个页面各搭一套卡片
        if (view is IDialogPage page)
        {
            if (page.Actions is { } actions) card.Actions = actions;
            if (page.Icon is { } icon) card.Icon = icon;
            if (page.PreferredWidth is { } preferred) card.Width = preferred;
            if (page.PreferredHeight is { } preferredHeight) card.Height = preferredHeight;
        }

        if (double.IsNaN(card.Width) && view is Control { Width: > 0 and var width }) card.Width = width;

        ScaleContent(card);
        return card;
    }

    /// <summary>
    /// 把卡片内容等比缩小（<see cref="yopet.UI.Theme.YopetLayout.DialogContentScale"/>）。
    /// 用 LayoutTransformControl 而不是逐个改字号/高度：控件是 Arc 的，属性各有各的默认值，
    /// 逐个覆盖必然漏；整块变换是唯一的「全局」做法，输入命中也不受影响。
    /// </summary>
    private static void ScaleContent(YopetDialogCard card)
    {
        var scale = yopet.UI.Theme.YopetLayout.DialogContentScale;
        if (Math.Abs(scale - 1d) < 0.001) return;
        if (card.Body is LayoutTransformControl) return;
        if (card.Body is not Control body) return;

        card.Body = null;   // 先摘下来，否则新父级会报「already has a parent」
        card.Body = new LayoutTransformControl
        {
            LayoutTransform = new ScaleTransform(scale, scale),
            Child = body,
        };
    }
}
