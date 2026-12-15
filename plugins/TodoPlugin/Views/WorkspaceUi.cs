using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using TodoPlugin.Devops;
using TodoPlugin.Summarization;

namespace TodoPlugin.Views;

/// <summary>工作区界面的小零件与配色映射，统一走 Arc 设计 token，跟随主题切换。</summary>
internal static class WorkspaceUi
{
    public static TextBlock Text(
        string? text,
        ArcDesignTokenKind color = ArcDesignTokenKind.TextSecondary,
        ArcDesignTokenKind? size = null,
        bool semibold = false,
        bool wrap = false,
        bool selectable = false)
    {
        var block = new TextBlock
        {
            Text = text ?? "",
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (semibold) block.FontWeight = FontWeight.SemiBold;
        ArcTokens.Bind(block, TextBlock.ForegroundProperty, color);
        ArcTokens.Bind(block, TextBlock.FontSizeProperty, size ?? ArcDesignTokenKind.TypeSM);
        return block;
    }

    public static SelectableTextBlock SelectableText(
        string? text,
        ArcDesignTokenKind color = ArcDesignTokenKind.TextSecondary,
        ArcDesignTokenKind? size = null,
        bool wrap = true)
    {
        var block = new SelectableTextBlock
        {
            Text = text ?? "",
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        ArcTokens.Bind(block, TextBlock.ForegroundProperty, color);
        ArcTokens.Bind(block, TextBlock.FontSizeProperty, size ?? ArcDesignTokenKind.TypeSM);
        return block;
    }

    public static LucideIcon Icon(
        LucideIconKind kind,
        double size = 14,
        ArcDesignTokenKind color = ArcDesignTokenKind.TextSecondary)
    {
        var icon = new LucideIcon
        {
            Kind = kind,
            Size = size,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(icon, ArcGlyph.ForegroundProperty, color);
        return icon;
    }

    public static Badge MakeBadge(string text, BadgeTone tone, BadgeSize size = BadgeSize.Small) =>
        new() { Content = text, Tone = tone, Size = size };

    public static Border Chip(string text)
    {
        var label = Text(text, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS);
        var border = new Border
        {
            Padding = new Thickness(7, 2, 7, 2),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 4, 4),
            Child = label,
        };
        ArcTokens.Bind(border, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(border, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        border.BindCornerRadius(ArcDesignTokenKind.RadiusPill);
        return border;
    }

    public static Border Panel(Control child, double padding = 12)
    {
        var border = new Border
        {
            Padding = new Thickness(padding),
            BorderThickness = new Thickness(1),
            Child = child,
        };
        ArcTokens.Bind(border, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(border, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        border.BindCornerRadius(ArcDesignTokenKind.RadiusControl);
        return border;
    }

    public static Border Divider(double top = 10, double bottom = 10)
    {
        var border = new Border
        {
            Height = 1,
            Margin = new Thickness(0, top, 0, bottom),
        };
        ArcTokens.Bind(border, Border.BackgroundProperty, ArcDesignTokenKind.BorderSubtle);
        return border;
    }

    /// <summary>横向可换行的标签/信息容器。</summary>
    public static WrapPanel Wrap(double horizontalSpacing = 6, double verticalSpacing = 6) => new()
    {
        Orientation = Orientation.Horizontal,
        ItemWidth = double.NaN,
        ItemHeight = double.NaN,
    };

    public static string InitialsOf(string? name)
    {
        var value = (name ?? "").Trim();
        if (value.Length == 0) return "?";

        var parts = value.Split(new[] { ' ', '.', '_', '-', '（', '(', '）', ')' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
            return (char.ToUpperInvariant(parts[0][0]).ToString() + char.ToUpperInvariant(parts[1][0]).ToString()).Trim();

        return value.Length >= 2
            ? value[..1].ToUpperInvariant() + value[1..2].ToLowerInvariant()
            : value.ToUpperInvariant();
    }

    public static BadgeTone StateTone(string? state)
    {
        var value = (state ?? "").Trim();
        if (value.Length == 0) return BadgeTone.Neutral;

        if (DevopsTicket.IsClosedState(value)) return BadgeTone.Neutral;
        if (value.Equals("Resolved", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Fixed", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Closed", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Done", StringComparison.OrdinalIgnoreCase))
            return BadgeTone.Success;
        if (value.Equals("Failed", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Blocked", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Rejected", StringComparison.OrdinalIgnoreCase))
            return BadgeTone.Danger;
        if (value.Equals("Retest", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Waiting", StringComparison.OrdinalIgnoreCase))
            return BadgeTone.Warning;
        if (value.Equals("Active", StringComparison.OrdinalIgnoreCase)
            || value.Equals("In Progress", StringComparison.OrdinalIgnoreCase)
            || value.Equals("Committed", StringComparison.OrdinalIgnoreCase))
            return BadgeTone.Info;

        return BadgeTone.Neutral;
    }

    public static BadgeTone TypeTone(string? type)
    {
        var value = (type ?? "").Trim();
        if (value.Equals("Bug", StringComparison.OrdinalIgnoreCase)) return BadgeTone.Danger;
        if (value.Contains("Requirement", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Feature", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Epic", StringComparison.OrdinalIgnoreCase))
            return BadgeTone.Info;
        if (value.Contains("Test", StringComparison.OrdinalIgnoreCase)) return BadgeTone.Warning;
        return BadgeTone.Neutral;
    }

    public static BadgeTone CategoryTone(string? category)
    {
        var value = (category ?? "").Trim();
        if (value == SummaryVocabulary.Todo || value.Contains("todo", StringComparison.OrdinalIgnoreCase))
            return BadgeTone.Warning;
        if (value == SummaryVocabulary.Fyi || value.Contains("FYI", StringComparison.OrdinalIgnoreCase))
            return BadgeTone.Info;
        return BadgeTone.Neutral;
    }

    public static BadgeTone EmailStatusTone(string? status)
    {
        var value = (status ?? "").Trim();
        if (value == SummaryVocabulary.Resolved || value == SummaryVocabulary.Closed
            || value.Contains("已解决", StringComparison.Ordinal) || value.Contains("已闭环", StringComparison.Ordinal))
            return BadgeTone.Success;
        if (value == SummaryVocabulary.Open || value == SummaryVocabulary.Pending)
            return BadgeTone.Warning;
        return BadgeTone.Neutral;
    }

    public static string FormatTime(DateTimeOffset? value, string format = "MM-dd HH:mm") =>
        value is { } time ? time.ToLocalTime().ToString(format, CultureInfo.CurrentUICulture) : "";

    public static string FormatFullTime(DateTimeOffset? value, string fallback = "—") =>
        value is { } time ? time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentUICulture) : fallback;

    public static string PriorityLabel(int? priority) => priority switch
    {
        1 => "P1",
        2 => "P2",
        3 => "P3",
        4 => "P4",
        _ => "",
    };

    public static Control MetaItem(LucideIconKind icon, string text)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 4),
        };
        panel.Children.Add(Icon(icon, 12, ArcDesignTokenKind.TextMuted));
        panel.Children.Add(Text(text, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS));
        return panel;
    }
}
