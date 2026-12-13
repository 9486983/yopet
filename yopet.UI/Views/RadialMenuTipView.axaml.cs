using Avalonia;
using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace yopet.Views;

/// <summary>径向菜单中心的说明卡（XAML 版）。</summary>
public partial class RadialMenuTipView : UserControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<RadialMenuTipView, string?>(nameof(Title));

    public static readonly StyledProperty<string?> DetailProperty =
        AvaloniaProperty.Register<RadialMenuTipView, string?>(nameof(Detail));

    public RadialMenuTipView()
    {
        InitializeComponent();

        ArcTokens.Bind(Card, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(Card, Border.BorderBrushProperty, ArcDesignTokenKind.Accent);
        ArcTokens.Bind(TitleBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(TitleBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeSM);
        ArcTokens.Bind(DetailBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(DetailBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Detail
    {
        get => GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TitleProperty)
            TitleBlock.Text = change.GetNewValue<string?>();
        else if (change.Property == DetailProperty)
        {
            var detail = change.GetNewValue<string?>();
            DetailBlock.Text = detail;
            DetailBlock.IsVisible = !string.IsNullOrWhiteSpace(detail);
        }
    }
}
