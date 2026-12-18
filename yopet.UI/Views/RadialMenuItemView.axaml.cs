using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace yopet.Views;

/// <summary>
/// 径向菜单的扇区（XAML 版）：底框 + 高亮层 + 图标与名称；
/// 悬停时胶囊被拉宽，在拉宽出来的那一侧显示描述文字，而「图标 + 名称」核心区留在折叠态原位。
/// </summary>
public partial class RadialMenuItemView : UserControl
{
    public static readonly StyledProperty<string?> Name2Property =
        AvaloniaProperty.Register<RadialMenuItemView, string?>(nameof(ItemName));

    public static readonly StyledProperty<double> HighlightOpacityProperty =
        AvaloniaProperty.Register<RadialMenuItemView, double>(nameof(HighlightOpacity));

    /// <summary>悬停态：高亮层显形（配合外部轻微放大），不改边框粗细。</summary>
    public static readonly StyledProperty<bool> IsHighlightedProperty =
        AvaloniaProperty.Register<RadialMenuItemView, bool>(nameof(IsHighlighted));

    /// <summary>折叠态宽度：核心区（图标 + 名称）按它居中，展开时核心区留在这个位置不动。</summary>
    public static readonly StyledProperty<double> CollapsedWidthProperty =
        AvaloniaProperty.Register<RadialMenuItemView, double>(nameof(CollapsedWidth), 88);

    /// <summary>描述文字（为空时不展示，也不会触发拉宽）。</summary>
    public static readonly StyledProperty<string?> DetailProperty =
        AvaloniaProperty.Register<RadialMenuItemView, string?>(nameof(Detail));

    /// <summary>描述显示在核心区左侧（向左拉宽）还是右侧（向右拉宽）。</summary>
    public static readonly StyledProperty<bool> DetailOnLeftProperty =
        AvaloniaProperty.Register<RadialMenuItemView, bool>(nameof(DetailOnLeft));

    /// <summary>是否处于拉宽态：只有拉宽后才显示描述文字。</summary>
    public static readonly StyledProperty<bool> ShowDetailProperty =
        AvaloniaProperty.Register<RadialMenuItemView, bool>(nameof(ShowDetail));

    private const double FramePaddingX = 16; // Frame 左右 Padding 8 + 8
    private const double IconReserve = 46;   // 图标 + 间距 + 内边距占位，用于限制名称最大宽度
    private const double DetailGap = 4;      // 描述文字一侧的额外留白
    private static readonly GridLength StarWidth = new(1, GridUnitType.Star); // 占满剩余宽度

    public RadialMenuItemView()
    {
        InitializeComponent();

        ArcTokens.Bind(Frame, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(Frame, Border.BorderBrushProperty, ArcDesignTokenKind.Border);
        ArcTokens.Bind(Highlight, Border.BackgroundProperty, ArcDesignTokenKind.AccentSubtle);
        ArcTokens.Bind(NameBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(NameBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);
        ArcTokens.Bind(DetailBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        ArcTokens.Bind(DetailBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);

        ApplyCollapsedWidth();
        ApplyDetailSide();
    }

    /// <summary>扇区名称（单行省略）。</summary>
    public string? ItemName
    {
        get => GetValue(Name2Property);
        set => SetValue(Name2Property, value);
    }

    public double HighlightOpacity
    {
        get => GetValue(HighlightOpacityProperty);
        set => SetValue(HighlightOpacityProperty, value);
    }

    public bool IsHighlighted
    {
        get => GetValue(IsHighlightedProperty);
        set => SetValue(IsHighlightedProperty, value);
    }

    public double CollapsedWidth
    {
        get => GetValue(CollapsedWidthProperty);
        set => SetValue(CollapsedWidthProperty, value);
    }

    public string? Detail
    {
        get => GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    public bool DetailOnLeft
    {
        get => GetValue(DetailOnLeftProperty);
        set => SetValue(DetailOnLeftProperty, value);
    }

    public bool ShowDetail
    {
        get => GetValue(ShowDetailProperty);
        set => SetValue(ShowDetailProperty, value);
    }

    public Control? Icon
    {
        get => IconHost.Content as Control;
        set => IconHost.Content = value;
    }

    /// <summary>量出描述文字单行显示所需的宽度（含与核心区之间的留白）。</summary>
    public double MeasureDetailWidth()
    {
        var text = DetailBlock.Text;
        if (string.IsNullOrWhiteSpace(text)) return 0;
        DetailBlock.Measure(Size.Infinity);
        var width = DetailBlock.DesiredSize.Width;
        if (width <= 0) width = text.Length * 12; // 字体尚未就绪时按字号粗估
        return width + DetailGap;
    }

    private void ApplyCollapsedWidth()
    {
        // 核心区占满折叠态内容宽度：折叠时居中在胶囊正中，展开时成为新胶囊的一端
        Core.Width = Math.Max(0, CollapsedWidth - FramePaddingX);
        NameBlock.MaxWidth = Math.Max(24, CollapsedWidth - IconReserve);
    }

    private void ApplyDetailSide()
    {
        var left = DetailOnLeft;

        // 列 0 / 列 1：核心区占 Auto，描述区占剩余空间（*）
        Grid.SetColumn(Core, left ? 1 : 0);
        Grid.SetColumn(DetailBlock, left ? 0 : 1);
        Row.ColumnDefinitions[0].Width = left ? StarWidth : GridLength.Auto;
        Row.ColumnDefinitions[1].Width = left ? GridLength.Auto : StarWidth;
        DetailBlock.TextAlignment = left ? TextAlignment.Right : TextAlignment.Left;
        DetailBlock.Margin = left ? new Thickness(0, 0, DetailGap, 0) : new Thickness(DetailGap, 0, 0, 0);
    }

    private void UpdateDetailVisibility()
    {
        DetailBlock.IsVisible = ShowDetail && !string.IsNullOrWhiteSpace(DetailBlock.Text);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == Name2Property)
        {
            NameBlock.Text = change.GetNewValue<string?>();
            NameBlock.MaxWidth = Math.Max(24, CollapsedWidth - IconReserve);
        }
        else if (change.Property == HighlightOpacityProperty)
            Highlight.Opacity = change.GetNewValue<double>();
        else if (change.Property == IsHighlightedProperty)
        {
            // 只切换高亮层透明度（配合外部轻微放大），不改边框粗细，避免悬停时布局抖动
            var on = change.GetNewValue<bool>();
            Highlight.Opacity = on ? 1 : 0;
        }
        else if (change.Property == CollapsedWidthProperty)
            ApplyCollapsedWidth();
        else if (change.Property == DetailProperty)
        {
            DetailBlock.Text = change.GetNewValue<string?>();
            UpdateDetailVisibility();
        }
        else if (change.Property == DetailOnLeftProperty)
            ApplyDetailSide();
        else if (change.Property == ShowDetailProperty)
            UpdateDetailVisibility();
    }
}
