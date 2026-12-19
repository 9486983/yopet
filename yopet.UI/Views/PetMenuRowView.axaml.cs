using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>
/// 宠物右键菜单的单行视图：支持分组标题、分隔线、动作按钮三种形态（见 PetMenuRowView.axaml）。
/// </summary>
public partial class PetMenuRowView : UserControl
{
    public PetMenuRowView()
    {
        InitializeComponent();
    }

    /// <summary>分组标题行（小号、弱化颜色、不可点击）。</summary>
    public void ConfigureHeading(string text, LucideIconKind? icon = null)
    {
        HeadingRow.IsVisible = true;
        SeparatorLine.IsVisible = false;
        ButtonHost.IsVisible = false;

        HeadingText.Text = YopetIcons.DisplayText(text);
        ArcTokens.Bind(HeadingText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        ArcTokens.Bind(HeadingText, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);

        if (icon is { } kind)
        {
            HeadingIcon.IsVisible = true;
            HeadingIcon.Kind = kind;
            ArcTokens.Bind(HeadingIcon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        }
        else
        {
            HeadingIcon.IsVisible = false;
        }
    }

    /// <summary>分隔线行。</summary>
    public void ConfigureSeparator()
    {
        HeadingRow.IsVisible = false;
        ButtonHost.IsVisible = false;
        SeparatorLine.IsVisible = true;
        ArcTokens.Bind(SeparatorLine, Border.BackgroundProperty, ArcDesignTokenKind.BorderSubtle);
    }

    /// <summary>动作行：Arc 幽灵按钮（危险操作走 Danger 变体），点击触发 <paramref name="onClick"/>。</summary>
    public void ConfigureAction(string text, LucideIconKind? icon, bool danger, Action onClick)
    {
        HeadingRow.IsVisible = false;
        SeparatorLine.IsVisible = false;
        ButtonHost.IsVisible = true;

        var button = danger
            ? YopetActions.Danger(text, icon)
            : YopetActions.Ghost(text, icon);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.MinHeight = 28;
        ArcTokens.Bind(button, TemplatedControl.FontSizeProperty, ArcDesignTokenKind.TypeSM);
        button.Padding = new Thickness(7, 0);
        button.Click += (_, _) => onClick();
        ButtonHost.Content = button;
    }
}
