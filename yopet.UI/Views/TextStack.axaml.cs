using Avalonia;
using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace yopet.Views;

/// <summary>两行文本块（标题 + 说明），用于按钮/选项内容。</summary>
public partial class TextStack : UserControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<TextStack, string?>(nameof(Title));

    public static readonly StyledProperty<string?> DetailProperty =
        AvaloniaProperty.Register<TextStack, string?>(nameof(Detail));

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<TextStack, double>(nameof(Spacing));

    /// <summary>主色按钮上的用法：两行文字都改用 OnAccent，说明行再降一点透明度。</summary>
    public static readonly StyledProperty<bool> OnAccentProperty =
        AvaloniaProperty.Register<TextStack, bool>(nameof(OnAccent));

    public TextStack()
    {
        InitializeComponent();

        ArcTokens.Bind(TitleBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(TitleBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeSM);
        ArcTokens.Bind(DetailBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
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

    public bool OnAccent
    {
        get => GetValue(OnAccentProperty);
        set => SetValue(OnAccentProperty, value);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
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
        else if (change.Property == SpacingProperty)
            Root.Spacing = change.GetNewValue<double>();
        else if (change.Property == OnAccentProperty && change.GetNewValue<bool>())
        {
            var theme = yopet.UI.ArcUi.CurrentTheme;
            TitleBlock.Foreground = new Avalonia.Media.SolidColorBrush(theme.OnAccent);
            DetailBlock.Foreground = new Avalonia.Media.SolidColorBrush(theme.OnAccent) { Opacity = 0.85 };
        }
    }
}
