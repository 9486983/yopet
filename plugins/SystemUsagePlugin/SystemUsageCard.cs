using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace SystemUsagePlugin;

/// <summary>
/// 悬浮气泡里的系统占用卡：左 CPU、右内存各占一半，显示大号百分比 + 细进度条，
/// 右列补充内存已用 / 总量。只创建一次，悬浮期间只原地更新数值，避免气泡反复闪动。
/// </summary>
internal sealed class SystemUsageCard
{
    private readonly TextBlock _cpuValue;
    private readonly TextBlock _memoryValue;
    private readonly TextBlock _memoryDetail;
    private readonly Border _cpuFill;
    private readonly Border _memoryFill;
    private readonly ScaleTransform _cpuScale = new(1, 1);
    private readonly ScaleTransform _memoryScale = new(1, 1);
    private ArcDesignTokenKind? _cpuKind;
    private ArcDesignTokenKind? _memoryKind;

    public Control Root { get; }

    public SystemUsageCard(Func<string, string> translate)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ClipToBounds = true,
        };

        var left = BuildColumn(
            translate("CpuLabel"),
            _cpuScale,
            out _cpuValue,
            out _cpuFill,
            out _);
        left.Margin = new Thickness(0, 0, 9, 0);

        var right = BuildColumn(
            translate("MemoryLabel"),
            _memoryScale,
            out _memoryValue,
            out _memoryFill,
            out _memoryDetail);
        right.Margin = new Thickness(9, 0, 0, 0);

        // 分隔线压在两列正中，两列始终严格各占一半
        var divider = new Border
        {
            Width = 1,
            Opacity = 0.7,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        ArcTokens.Bind(divider, Border.BackgroundProperty, ArcDesignTokenKind.Border);
        Grid.SetColumnSpan(divider, 2);

        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        grid.Children.Add(divider);

        Root = grid;
    }

    public void Update(double cpuPercent, double memoryPercent, long memoryUsedBytes, long memoryTotalBytes)
    {
        var cpu = Math.Clamp(cpuPercent, 0, 100);
        var mem = Math.Clamp(memoryPercent, 0, 100);

        _cpuValue.Text = $"{cpu:0.0}%";
        _memoryValue.Text = $"{mem:0.0}%";
        var (totalValue, usedValue, unit) = FormatMemory(memoryUsedBytes, memoryTotalBytes);
        _memoryDetail.Text = $"{usedValue:0.#} / {totalValue:0.#} {unit}";

        _cpuScale.ScaleX = cpu / 100.0;
        _memoryScale.ScaleX = mem / 100.0;
        UpdateHealth(_cpuFill, ref _cpuKind, cpu);
        UpdateHealth(_memoryFill, ref _memoryKind, mem);
    }

    private static StackPanel BuildColumn(
        string label,
        ScaleTransform fillScale,
        out TextBlock value,
        out Border fill,
        out TextBlock detail)
    {
        var column = new StackPanel { Spacing = 4 };

        var labelBlock = new TextBlock
        {
            Text = label,
            FontSize = 9,
            FontWeight = FontWeight.Medium,
            LetterSpacing = 0.2,
        };
        ArcTokens.Bind(labelBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        column.Children.Add(labelBlock);

        value = new TextBlock
        {
            Text = "—",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
        };
        ArcTokens.Bind(value, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        column.Children.Add(value);

        var track = new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
        };
        ArcTokens.Bind(track, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);

        fill = new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            RenderTransform = fillScale,
        };
        ArcTokens.Bind(fill, Border.BackgroundProperty, ArcDesignTokenKind.Success);

        var bar = new Grid();
        bar.Children.Add(track);
        bar.Children.Add(fill);
        column.Children.Add(bar);

        detail = new TextBlock
        {
            Text = "",
            FontSize = 9,
            MinHeight = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        ArcTokens.Bind(detail, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        column.Children.Add(detail);

        return column;
    }

    private static void UpdateHealth(Border fill, ref ArcDesignTokenKind? currentKind, double percent)
    {
        var kind = HealthToken(percent);
        if (currentKind == kind) return;
        currentKind = kind;
        ArcTokens.Bind(fill, Border.BackgroundProperty, kind);
    }

    private static ArcDesignTokenKind HealthToken(double percent) => percent switch
    {
        >= 85 => ArcDesignTokenKind.Danger,
        >= 60 => ArcDesignTokenKind.Warning,
        _ => ArcDesignTokenKind.Success,
    };

    private static (double Total, double Used, string Unit) FormatMemory(long usedBytes, long totalBytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var i = 0;
        double divisor = 1;
        double total = totalBytes;
        while (total >= 1024 && i < units.Length - 1)
        {
            total /= 1024;
            divisor *= 1024;
            i++;
        }
        return (total, usedBytes / divisor, units[i]);
    }
}
