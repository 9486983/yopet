using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;

namespace AirPodsPlugin.Views;

/// <summary>电量环下方百分比前缀：无（双耳/仓合并时）、左耳、右耳、充电仓。</summary>
internal enum BatteryLabelKind
{
    None,
    Left,
    Right,
    Case,
}

/// <summary>
/// iPhone 弹窗同款电量指示：绿色圆环（按电量填充）+ 环内充电闪电 + 环下百分比。
/// 显示单个耳机/充电仓时，百分比前再带一个标记（Ⓛ / Ⓡ / 电池图标）。
/// </summary>
internal sealed class BatteryBadge
{
    private static readonly IBrush Green = new SolidColorBrush(Color.Parse("#FF34C759"));

    private readonly Arc _valueArc;
    private readonly LucideIcon _bolt;
    private readonly TextBlock _percentText;

    public Control Root { get; }

    public BatteryBadge(double ringSize = 30, double fontSize = 11, BatteryLabelKind labelKind = BatteryLabelKind.None)
    {
        var track = new Ellipse
        {
            Width = ringSize,
            Height = ringSize,
            StrokeThickness = ringSize >= 28 ? 3.2 : 2.8,
            Fill = null,
            Opacity = 0.32,
        };
        ArcTokens.Bind(track, Shape.StrokeProperty, ArcDesignTokenKind.TextMuted);

        _valueArc = new Arc
        {
            Width = ringSize,
            Height = ringSize,
            Stroke = Green,
            StrokeThickness = ringSize >= 28 ? 3.2 : 2.8,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            StartAngle = -90,
            SweepAngle = 0,
            IsHitTestVisible = false,
        };

        _bolt = new LucideIcon
        {
            Kind = LucideIconKind.Zap,
            Size = Math.Round(ringSize * 0.4),
            Foreground = Green,
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var ring = new Grid
        {
            Width = ringSize,
            Height = ringSize,
            Children = { track, _valueArc, _bolt },
        };

        _percentText = new TextBlock
        {
            Text = "—",
            FontSize = fontSize,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(_percentText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        Control caption;
        if (labelKind == BatteryLabelKind.None)
        {
            _percentText.HorizontalAlignment = HorizontalAlignment.Center;
            caption = _percentText;
        }
        else
        {
            caption = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { CreateMark(labelKind), _percentText },
            };
        }

        Root = new StackPanel
        {
            Spacing = 3,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { ring, caption },
        };
    }

    public void Update(int? percent, bool charging)
    {
        if (percent is not { } value)
        {
            _valueArc.SweepAngle = 0;
            _bolt.IsVisible = false;
            _percentText.Text = "—";
            return;
        }

        var clamped = Math.Clamp(value, 0, 100);
        _valueArc.SweepAngle = clamped >= 100 ? 359.99 : clamped / 100.0 * 360.0;
        _bolt.IsVisible = charging;
        _percentText.Text = $"{clamped}%";
    }

    /// <summary>Ⓛ / Ⓡ 黑底白字圆标，或充电仓的小电池图标（深色主题下自动反色）。</summary>
    private static Control CreateMark(BatteryLabelKind kind)
    {
        if (kind == BatteryLabelKind.Case)
        {
            var icon = new LucideIcon
            {
                Kind = LucideIconKind.BatteryMedium,
                Size = 9,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(icon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.Background);

            var box = new Border
            {
                Width = 13,
                Height = 13,
                CornerRadius = new CornerRadius(4),
                Child = icon,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(box, Border.BackgroundProperty, ArcDesignTokenKind.Foreground);
            return box;
        }

        var letter = new TextBlock
        {
            Text = kind == BatteryLabelKind.Left ? "L" : "R",
            FontSize = 8,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(letter, TextBlock.ForegroundProperty, ArcDesignTokenKind.Background);

        var circle = new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            Child = letter,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(circle, Border.BackgroundProperty, ArcDesignTokenKind.Foreground);
        return circle;
    }
}
