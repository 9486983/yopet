using Avalonia;
using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace yopet.Views;

/// <summary>径向菜单的扇区（XAML 版）：底框 + 高亮层 + 图标与名称。</summary>
public partial class RadialMenuItemView : UserControl
{
    public static readonly StyledProperty<string?> Name2Property =
        AvaloniaProperty.Register<RadialMenuItemView, string?>(nameof(ItemName));

    public static readonly StyledProperty<double> HighlightOpacityProperty =
        AvaloniaProperty.Register<RadialMenuItemView, double>(nameof(HighlightOpacity));

    /// <summary>悬停态：高亮层显形 + 边框加粗（两者一起变，避免调用方各改一半）。</summary>
    public static readonly StyledProperty<bool> IsHighlightedProperty =
        AvaloniaProperty.Register<RadialMenuItemView, bool>(nameof(IsHighlighted));

    public RadialMenuItemView()
    {
        InitializeComponent();

        ArcTokens.Bind(Frame, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(Frame, Border.BorderBrushProperty, ArcDesignTokenKind.Border);
        ArcTokens.Bind(Highlight, Border.BackgroundProperty, ArcDesignTokenKind.AccentSubtle);
        ArcTokens.Bind(NameBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(NameBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);
    }

    /// <summary>扇区名称（会做单行/两行省略）。</summary>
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

    public Control? Icon
    {
        get => IconHost.Content as Control;
        set => IconHost.Content = value;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == Name2Property)
        {
            NameBlock.Text = change.GetNewValue<string?>();
            NameBlock.MaxWidth = Math.Max(24, Width - 46);
        }
        else if (change.Property == HighlightOpacityProperty)
            Highlight.Opacity = change.GetNewValue<double>();
        else if (change.Property == IsHighlightedProperty)
        {
            var on = change.GetNewValue<bool>();
            Highlight.Opacity = on ? 1 : 0;
            Frame.BorderThickness = new Thickness(on ? 2 : 1);
        }
    }
}
