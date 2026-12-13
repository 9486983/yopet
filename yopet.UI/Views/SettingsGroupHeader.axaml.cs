using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>设置分组标题（XAML 版）：图标 + 标题 + 可选说明。</summary>
public partial class SettingsGroupHeader : UserControl
{
    public SettingsGroupHeader()
    {
        InitializeComponent();

        ArcTokens.Bind(TitleBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(TitleBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeSM);
        ArcTokens.Bind(DescriptionBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        ArcTokens.Bind(DescriptionBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);
    }

    public SettingsGroupHeader(string title, string? description, LucideIconKind icon) : this()
    {
        TitleBlock.Text = YopetIcons.DisplayText(title);
        IconHost.Content = YopetIcons.Create(icon, 14);

        DescriptionBlock.Text = description;
        DescriptionBlock.IsVisible = !string.IsNullOrWhiteSpace(description);
    }
}
