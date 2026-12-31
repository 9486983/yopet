using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AiQuotaPlugin.Providers;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Components;

namespace AiQuotaPlugin.Views;

/// <summary>
/// 额度卡片的渲染工厂 —— 完整卡片（大号主指标 + 进度条 + 分窗口用量 + 重置时间）
/// 和「Agent 中心 · 概览」里的紧凑行共用同一套健康度着色规则。
/// 视图只负责渲染，数据由 <see cref="QuotaModule"/> 的查询回调提供。
/// </summary>
public static class QuotaCardFactory
{
    /// <summary>完整额度卡片：主指标 + 进度条 + 分窗口用量。</summary>
    public static Control BuildCard(QuotaCardData data, Func<string, string> t)
    {
        var surface = new YopetSurface
        {
            Padding = new Thickness(10, 9, 10, 9),
            Child = new StackPanel { Spacing = 7 },
        };

        var stack = (StackPanel)surface.Child!;
        stack.Children.Add(BuildHeader(data));

        if (data.Error != null)
        {
            var error = new TextBlock
            {
                Text = data.Error,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
            };
            ArcTokens.Bind(error, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);
            stack.Children.Add(error);
            return surface;
        }

        stack.Children.Add(BuildPrimary(data, t));

        if (data.PrimaryPercent is { } percent)
            stack.Children.Add(BuildBar(percent, data.Health));

        if (data.Metrics.Count > 0)
            stack.Children.Add(BuildMetrics(data, t));

        return surface;
    }

    /// <summary>概览页的紧凑行：图标 + 服务名 + 主指标 + 健康度状态点（一行看完）。</summary>
    public static Control BuildCompactRow(QuotaCardData data, Func<string, string> t)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = YopetIcons.Create(data.Emoji, 12, LucideIconKind.Activity);
        icon.Margin = new Thickness(0, 0, 6, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var name = new TextBlock
        {
            Text = data.Service,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(name, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var value = new TextBlock
        {
            Text = data.Error != null ? "—" : data.PrimaryValue,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 128,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(value, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var dot = new Border
        {
            Width = 5,
            Height = 5,
            CornerRadius = new CornerRadius(2.5),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(dot, Border.BackgroundProperty, HealthToken(data.Health));
        if (data.Error != null) ToolTip.SetTip(dot, data.Error);
        else if (!string.IsNullOrWhiteSpace(data.Status)) ToolTip.SetTip(dot, data.Status);

        right.Children.Add(value);
        right.Children.Add(dot);

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(name, 1);
        Grid.SetColumn(right, 2);
        grid.Children.Add(icon);
        grid.Children.Add(name);
        grid.Children.Add(right);

        return new YopetSurface
        {
            Padding = new Thickness(10, 7, 10, 7),
            Child = grid,
        };
    }

    /// <summary>
    /// 气泡里的额度摘要：气泡本身就是表面，不套卡片壳；用紧凑两行 + 细进度条展示，
    /// 宽度交给气泡宿主统一约束（和气泡原宽 220 对齐）。内容由调用方在 UI 线程构建。
    /// </summary>
    public static Control BuildBubbleSummary(IReadOnlyList<QuotaCardData> cards, Func<string, string> t)
    {
        var root = new StackPanel
        {
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        for (var i = 0; i < cards.Count; i++)
        {
            if (i > 0)
                root.Children.Add(BuildBubbleSeparator());

            root.Children.Add(BuildBubbleRow(cards[i], t));
        }

        return root;
    }

    /// <summary>
    /// 加载中的气泡骨架：占位积木统一取自 <see cref="SkeletonPlaceholder"/>。
    /// 与真实气泡行对齐但更稀疏——同一行靠得近的内容（图标 + 服务名、标签 + 剩余百分比）各合成一块，
    /// 只有隔得开的右侧数值 / 重置时间才单独一块；真实内容没有头像，这里也没有。
    /// </summary>
    public static Control BuildBubbleSkeleton()
    {
        // 内置来源通常两个（DeepSeek / OpenCode Go），占位先按两行铺
        const int sourceRowCount = 2;

        var root = new StackPanel
        {
            Spacing = SkeletonPlaceholder.GroupGap,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        for (var i = 0; i < sourceRowCount; i++)
        {
            if (i > 0)
                root.Children.Add(BuildBubbleSeparator());

            root.Children.Add(BuildBubbleSkeletonRow());
        }

        return SkeletonPlaceholder.Animate(root);
    }

    /// <summary>一行来源占位：名称 / 主指标、标签 / 重置时间、细进度条。</summary>
    private static Control BuildBubbleSkeletonRow()
    {
        const double lineSpacing = 7;

        var section = new StackPanel { Spacing = lineSpacing };

        // 第一行：图标 + 服务名靠得近 → 合并一块；主指标在右侧 → 单独一块
        section.Children.Add(SkeletonPlaceholder.Row(leftWidth: 72, rightWidth: 44, height: 10));

        // 第二行：标签 + 剩余百分比 → 一块；重置时间在右侧 → 单独一块
        section.Children.Add(SkeletonPlaceholder.Row(leftWidth: 104, rightWidth: 30, height: 7));

        // 进度条占位（与 BuildBar 同为 4 高）
        section.Children.Add(SkeletonPlaceholder.Bar());

        return section;
    }

    /// <summary>没有可展示数据时的气泡提示内容。</summary>
    public static Control BuildBubbleMessage(string message)
    {
        var text = new TextBlock
        {
            Text = message,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
        };
        ArcTokens.Bind(text, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        return text;
    }

    private static Border BuildBubbleSeparator()
    {
        var separator = new Border
        {
            Height = 1,
            CornerRadius = new CornerRadius(0.5),
        };
        ArcTokens.Bind(separator, Border.BackgroundProperty, ArcDesignTokenKind.Border);
        return separator;
    }

    private static Control BuildBubbleRow(QuotaCardData data, Func<string, string> t)
    {
        var section = new StackPanel { Spacing = 3 };

        // 第一行：服务名 + 健康度点，右侧直接给主指标
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = YopetIcons.Create(data.Emoji, 12, LucideIconKind.Activity);
        icon.Margin = new Thickness(0, 0, 4, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(icon, 0);

        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var name = new TextBlock
        {
            Text = data.Service,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(name, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var dot = new Border
        {
            Width = 5,
            Height = 5,
            CornerRadius = new CornerRadius(2.5),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(dot, Border.BackgroundProperty, HealthToken(data.Health));
        if (!string.IsNullOrWhiteSpace(data.Status)) ToolTip.SetTip(dot, data.Status);

        title.Children.Add(name);
        title.Children.Add(dot);
        Grid.SetColumn(title, 1);

        var value = new TextBlock
        {
            Text = data.Error != null ? "—" : data.PrimaryValue,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            MaxWidth = 112,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(value, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        Grid.SetColumn(value, 2);

        header.Children.Add(icon);
        header.Children.Add(title);
        header.Children.Add(value);
        section.Children.Add(header);

        if (data.Error != null)
        {
            var error = new TextBlock
            {
                Text = data.Error,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 9,
            };
            ArcTokens.Bind(error, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);
            section.Children.Add(error);
            return section;
        }

        // 第二行：标签 + 剩余百分比；右侧重置时间（没有就隐藏整行）
        var subParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(data.PrimaryLabel))
            subParts.Add(data.PrimaryLabel);
        if (data.PrimaryPercent is { } percent)
            subParts.Add(string.Format(t("Remaining"), Math.Clamp(100 - percent, 0, 100)));

        var resetText = string.IsNullOrWhiteSpace(data.ResetText) || data.ResetText == "—"
            ? null
            : data.ResetText;

        if (subParts.Count > 0 || resetText != null)
        {
            var sub = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

            if (subParts.Count > 0)
            {
                var left = Muted(string.Join(" · ", subParts), 9);
                left.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(left, 0);
                sub.Children.Add(left);
            }

            if (resetText != null)
            {
                var reset = Muted(resetText, 9);
                reset.HorizontalAlignment = HorizontalAlignment.Right;
                reset.VerticalAlignment = VerticalAlignment.Center;
                ToolTip.SetTip(reset, string.Format(t("ResetAt"), resetText));
                Grid.SetColumn(reset, 1);
                sub.Children.Add(reset);
            }

            section.Children.Add(sub);
        }

        if (data.PrimaryPercent is { } used)
            section.Children.Add(BuildBar(used, data.Health));

        if (data.Metrics.Count > 0)
        {
            var parts = data.Metrics.Select(metric =>
                $"{metric.Label} {string.Format(t("PercentValue"), metric.PercentUsed)}");
            var metrics = Muted(string.Join(" · ", parts), 9);
            metrics.TextWrapping = TextWrapping.Wrap;
            section.Children.Add(metrics);
        }

        return section;
    }

    // ──────────────────────────────────────────────
    //  卡片内部
    // ──────────────────────────────────────────────

    private static Control BuildHeader(QuotaCardData data)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = YopetIcons.Create(data.Emoji, 13, LucideIconKind.Activity);
        icon.Margin = new Thickness(0, 0, 5, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var name = new TextBlock
        {
            Text = data.Service,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(name, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var chip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var dot = new Border
        {
            Width = 5,
            Height = 5,
            CornerRadius = new CornerRadius(2.5),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(dot, Border.BackgroundProperty, HealthToken(data.Health));

        var status = new TextBlock { Text = data.Status, FontSize = 9 };
        ArcTokens.Bind(status, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        chip.Children.Add(dot);
        chip.Children.Add(status);

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(name, 1);
        Grid.SetColumn(chip, 2);
        grid.Children.Add(icon);
        grid.Children.Add(name);
        grid.Children.Add(chip);
        return grid;
    }

    private static Control BuildPrimary(QuotaCardData data, Func<string, string> t)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

        var left = new StackPanel { Spacing = 1 };
        var value = new TextBlock
        {
            Text = data.PrimaryValue,
            // 余额可能是 "¥12.34 / $0.50"，过长时降一档字号避免换行拥挤
            FontSize = data.PrimaryValue.Length > 12 ? 15 : 21,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        ArcTokens.Bind(value, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        left.Children.Add(value);
        left.Children.Add(Muted(data.PrimaryLabel, 10));

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        if (data.PrimaryPercent is { } percent)
        {
            var right = new StackPanel
            {
                Spacing = 1,
                VerticalAlignment = VerticalAlignment.Bottom,
            };

            var remaining = new TextBlock
            {
                Text = string.Format(t("Remaining"), Math.Clamp(100 - percent, 0, 100)),
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            ArcTokens.Bind(remaining, TextBlock.ForegroundProperty, HealthToken(data.Health));
            right.Children.Add(remaining);

            // 顶部显示「本月」的重置时间（卡片级 ResetText），指标行各显示自己的
            if (!string.IsNullOrWhiteSpace(data.ResetText) && data.ResetText != "—")
            {
                var topReset = Muted(data.ResetText, 9);
                topReset.HorizontalAlignment = HorizontalAlignment.Right;
                ToolTip.SetTip(topReset, string.Format(t("ResetAt"), data.ResetText));
                right.Children.Add(topReset);
            }

            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
        }

        return grid;
    }

    /// <summary>两段式进度条：轨道 + 按健康度着色的填充。</summary>
    private static Control BuildBar(double percent, QuotaHealth health)
    {
        var used = Math.Clamp(percent, 0, 100);
        var rest = Math.Max(0.01, 100 - used);

        var grid = new Grid
        {
            Height = 4,
            ColumnDefinitions = new ColumnDefinitions(
                string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0:0.##}*,{1:0.##}*", used, rest)),
        };

        var track = new Border
        {
            CornerRadius = new CornerRadius(2),
            Height = 4,
        };
        ArcTokens.Bind(track, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        Grid.SetColumnSpan(track, 2);

        var fill = new Border
        {
            CornerRadius = new CornerRadius(2),
            Height = 4,
        };
        ArcTokens.Bind(fill, Border.BackgroundProperty, HealthToken(health));

        grid.Children.Add(track);
        grid.Children.Add(fill);
        return grid;
    }

    /// <summary>分窗口用量（滚动 / 本周 / 本月）。</summary>
    private static Control BuildMetrics(QuotaCardData data, Func<string, string> t)
    {
        // 所有行共用一个 Grid：时间列是同一条「自动宽度」列，起点自然对齐成一条竖线
        var grid = new Grid
        {
            Margin = new Thickness(0, 2, 0, 0),
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions(),
        };

        for (var i = 0; i < data.Metrics.Count; i++)
        {
            var metric = data.Metrics[i];
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            var left = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 2),
            };

            var label = Muted(metric.Label, 9);
            label.TextWrapping = TextWrapping.NoWrap;
            left.Children.Add(label);

            var value = new TextBlock
            {
                Text = string.Format(t("PercentValue"), metric.PercentUsed),
                FontSize = 10,
                FontWeight = FontWeight.Medium,
            };
            ArcTokens.Bind(value, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
            left.Children.Add(value);

            Grid.SetColumn(left, 0);
            Grid.SetRow(left, i);
            grid.Children.Add(left);

            var reset = Muted(metric.ResetText ?? string.Empty, 9);
            reset.TextWrapping = TextWrapping.NoWrap;
            reset.VerticalAlignment = VerticalAlignment.Center;
            // 时间统一从这个列起点开始写，纵向看是一条直线
            reset.HorizontalAlignment = HorizontalAlignment.Left;
            reset.Margin = new Thickness(12, 0, 0, 2);
            if (!string.IsNullOrWhiteSpace(metric.ResetText))
                ToolTip.SetTip(reset, string.Format(t("ResetAt"), metric.ResetText));

            Grid.SetColumn(reset, 1);
            Grid.SetRow(reset, i);
            grid.Children.Add(reset);
        }

        return grid;
    }

    // ──────────────────────────────────────────────
    //  小工具
    // ──────────────────────────────────────────────

    private static TextBlock Muted(string text, double fontSize)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            TextWrapping = TextWrapping.Wrap,
        };
        ArcTokens.Bind(block, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        return block;
    }

    private static ArcDesignTokenKind HealthToken(QuotaHealth health) => health switch
    {
        QuotaHealth.Critical => ArcDesignTokenKind.Danger,
        QuotaHealth.Warning => ArcDesignTokenKind.Warning,
        QuotaHealth.Ok => ArcDesignTokenKind.Success,
        _ => ArcDesignTokenKind.TextMuted,
    };
}
