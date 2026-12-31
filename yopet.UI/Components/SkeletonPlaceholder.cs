using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using yopet.UI.Theme;

namespace yopet.UI.Components;

/// <summary>
/// 统一的骨架占位工具：列表 / 卡片 / 气泡的「加载中」占位都从这里取积木，风格一致。
/// 排版约定（保持稀疏，不把真实界面的每个小元素都描一遍）：
///   • 同一行里靠得近的内容合并成一个占位块（例如 图标 + 名称）；
///   • 只有同一行左右隔得比较开时才拆成两块（例如 名称 vs 右侧数值）；
///   • 行距宽松，占位块用胶囊形；
///   • 组合形态传入的高度只作保底（MinHeight），内容自然撑开，不会被裁掉底部。
/// 根节点用 <see cref="Animate{T}"/> 挂上呼吸动画：进可视树才跑，离树自动停。
/// </summary>
public static class SkeletonPlaceholder
{
    /// <summary>文字占位块的标准高度。</summary>
    public const double LineHeight = 9;

    /// <summary>细条（进度条）占位高度。</summary>
    public const double ThinHeight = 4;

    /// <summary>同一组内相邻两行的默认间距。</summary>
    public const double LineGap = 10;

    /// <summary>气泡等自定义骨架里，两组占位（例如两个来源）之间的默认间距。</summary>
    public const double GroupGap = 10;

    /// <summary>达到这个高度就当作「高卡片」，额外画一组分窗口用量占位（对应额度卡的 5h / 本周行）。</summary>
    private const double TallCardMinHeight = 110;

    // ──────────────────────────────────────────────
    //  积木
    // ──────────────────────────────────────────────

    /// <summary>
    /// 单个占位块（胶囊形）；<paramref name="width"/> 传 NaN 表示撑满可用宽度，
    /// 指定宽度时默认左对齐（与真实内容的左对齐排版一致）。
    /// </summary>
    public static Border Block(double width = double.NaN, double height = LineHeight)
    {
        var block = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(height / 2),
            HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
        };

        var key = SkeletonTokens.Key(SkeletonTokenKind.BlockColor);
        if (Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush)
            block.Background = brush;
        else
            ArcTokens.Bind(block, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);

        return block;
    }

    /// <summary>整行细条（进度条占位）。</summary>
    public static Border Bar(double height = ThinHeight) => Block(double.NaN, height);

    /// <summary>
    /// 同一行左右两块：左边一块（名称/标签等），右边一块较短的（数值/时间等）。
    /// 只有左右隔得比较开才用；<paramref name="rightWidth"/> 传 0 表示只有左边一块。
    /// </summary>
    public static Control Row(double leftWidth, double rightWidth = 0, double height = LineHeight)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

        var left = Block(leftWidth, height);
        left.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        if (rightWidth > 0)
        {
            var right = Block(rightWidth, height);
            right.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
        }

        return grid;
    }

    // ──────────────────────────────────────────────
    //  组合
    // ──────────────────────────────────────────────

    /// <summary>若干列表行占位（标题 + 右侧操作）；<paramref name="rowHeight"/> 作保底高度，和真实行对齐。</summary>
    public static Control Rows(int count, double rowHeight = 34, double spacing = YopetLayout.Gap)
    {
        var stack = new StackPanel { Spacing = spacing };
        for (var i = 0; i < count; i++)
            stack.Children.Add(BuildRowSurface(rowHeight));
        return Animate(stack);
    }

    /// <summary>若干卡片占位；高度逐个指定（作保底高度，和真实卡片对齐）。</summary>
    public static Control Cards(params double[] heights)
    {
        var stack = new StackPanel { Spacing = YopetLayout.Gap };
        foreach (var height in heights)
            stack.Children.Add(BuildCardSurface(height));
        return Animate(stack);
    }

    /// <summary>若干单行紧凑行占位（左名称 + 右数值，适合概览摘要）。</summary>
    public static Control CompactRows(int count, double spacing = 4)
    {
        var stack = new StackPanel { Spacing = spacing };
        for (var i = 0; i < count; i++)
            stack.Children.Add(BuildCompactRowSurface());
        return Animate(stack);
    }

    // ──────────────────────────────────────────────
    //  呼吸动画
    // ──────────────────────────────────────────────

    /// <summary>给骨架根节点挂上呼吸动画（进可视树才跑，离树即停）；返回同一个根方便链式调用。</summary>
    public static T Animate<T>(T root) where T : Control
    {
        const double periodMs = 1600;
        const double minOpacity = 0.52;

        DispatcherTimer? timer = null;
        var clock = new System.Diagnostics.Stopwatch();

        root.AttachedToVisualTree += (_, _) =>
        {
            if (timer != null) return;
            clock.Restart();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            timer.Tick += (_, _) =>
            {
                var phase = clock.Elapsed.TotalMilliseconds % periodMs / periodMs;
                var wave = (Math.Cos(phase * Math.PI * 2) + 1) / 2;
                root.Opacity = minOpacity + (1 - minOpacity) * wave;
            };
            timer.Start();
        };
        root.DetachedFromVisualTree += (_, _) =>
        {
            timer?.Stop();
            timer = null;
            root.Opacity = 1;
        };

        return root;
    }

    // ──────────────────────────────────────────────
    //  内部：具体形态（都只是 Block/Row/Bar 的稀疏组合）
    // ──────────────────────────────────────────────

    private static Control BuildRowSurface(double rowHeight)
    {
        var content = Row(leftWidth: 84, rightWidth: 44);
        content.VerticalAlignment = VerticalAlignment.Center;

        return new YopetSurface
        {
            Padding = new Thickness(8, 4),
            MinHeight = rowHeight,
            Child = content,
        };
    }

    private static Control BuildCardSurface(double height)
    {
        var content = new StackPanel
        {
            Spacing = LineGap,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // 标题行：图标 + 名称（并成一块） / 右侧状态
        content.Children.Add(Row(leftWidth: 72, rightWidth: 46, height: LineGap));
        // 主指标（比其他行长、厚一点）
        content.Children.Add(Block(104, 18));
        // 进度条
        content.Children.Add(Bar());

        if (height >= TallCardMinHeight)
        {
            // 高卡片多一组分窗口用量
            content.Children.Add(Row(leftWidth: 90, rightWidth: 38, height: 8));
            content.Children.Add(Block(66, 8));
        }

        return new YopetSurface
        {
            Padding = new Thickness(10, 9, 10, 9),
            MinHeight = height,
            Child = content,
        };
    }

    private static Control BuildCompactRowSurface() => new YopetSurface
    {
        Padding = new Thickness(10, 7, 10, 7),
        Child = Row(leftWidth: 64, rightWidth: 38),
    };
}
