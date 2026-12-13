using Avalonia;
using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>设置分组标题（XAML 版）：图标 + 标题 + 可选说明。</summary>
public partial class SettingsGroupHeader : UserControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<SettingsGroupHeader, string?>(nameof(Title));

    public static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<SettingsGroupHeader, string?>(nameof(Description));

    public static readonly StyledProperty<LucideIconKind> IconProperty =
        AvaloniaProperty.Register<SettingsGroupHeader, LucideIconKind>(nameof(Icon), LucideIconKind.Puzzle);

    public SettingsGroupHeader()
    {
        InitializeComponent();

        ArcTokens.Bind(TitleBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(TitleBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeSM);
        ArcTokens.Bind(DescriptionBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        ArcTokens.Bind(DescriptionBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public LucideIconKind Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TitleProperty)
            TitleBlock.Text = YopetIcons.DisplayText(change.GetNewValue<string?>());
        else if (change.Property == DescriptionProperty)
        {
            var description = change.GetNewValue<string?>();
            DescriptionBlock.Text = description;
            DescriptionBlock.IsVisible = !string.IsNullOrWhiteSpace(description);
        }
        else if (change.Property == IconProperty)
            IconHost.Content = YopetIcons.Create(change.GetNewValue<LucideIconKind>(), 14);
    }
}
