using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Animation;
using yopet.UI.Components;

namespace AgentHooksPlugin.Views;

/// <summary>卡片数据：由模块提供，视图只负责渲染。</summary>
public sealed record AgentCardData(
    string Id,
    string Emoji,
    string Name,
    string Description,
    string StatusText,
    bool Running);

/// <summary>
/// Agent 活动列表 —— 每个助手一行卡片：图标、名称 + 说明、状态点、设置、启停。
/// 原「Agent 钩子看板」去掉外框卡片后嵌进「Agent 中心」的概览页；卡片视觉与旧版保持一致。
/// </summary>
public sealed class AgentListView : StackPanel
{
    private const double RowIconSize = 13;
    private const double IconButtonSize = 24;
    private const double IconGlyphSize = 13;
    private const double IconButtonRadius = IconButtonSize / 2;

    private readonly Func<IReadOnlyList<AgentCardData>> _load;
    private readonly Action<string> _toggle;
    private readonly Action<string> _openProviderSettings;
    private readonly Func<string, string> _t;
    private readonly Func<bool>? _canToggle;

    public AgentListView(
        Func<IReadOnlyList<AgentCardData>> load,
        Action<string> toggle,
        Action<string> openProviderSettings,
        Func<string, string> localize,
        Func<bool>? canToggle = null)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _toggle = toggle ?? throw new ArgumentNullException(nameof(toggle));
        _openProviderSettings = openProviderSettings ?? throw new ArgumentNullException(nameof(openProviderSettings));
        _t = localize ?? throw new ArgumentNullException(nameof(localize));
        _canToggle = canToggle;

        Orientation = Orientation.Vertical;
        Spacing = 4;
    }

    /// <summary>重新读取 Provider 列表并重绘（卡片数量固定，重绘不闪）。</summary>
    public void Reload()
    {
        Children.Clear();
        foreach (var item in _load())
            Children.Add(BuildCard(item));

        MotionKit.Reveal(this, 6, 0);
    }

    private Control BuildCard(AgentCardData data)
    {
        // 单行卡片：图标 | 名称 + 说明 | 状态点 + 设置/启停
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = YopetIcons.Create(data.Emoji, RowIconSize, LucideIconKind.Ghost);
        icon.Margin = new Thickness(0, 0, 6, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock
        {
            Text = data.Name,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(name, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var desc = new TextBlock
        {
            Text = data.Description,
            FontSize = 9,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(desc, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        text.Children.Add(name);
        text.Children.Add(desc);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var dot = new Border
        {
            Width = 5,
            Height = 5,
            CornerRadius = new CornerRadius(2.5),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 3, 0),
        };
        ArcTokens.Bind(dot, Border.BackgroundProperty,
            data.Running ? ArcDesignTokenKind.Success : ArcDesignTokenKind.TextMuted);

        var settings = CreateIconButton(LucideIconKind.Settings, _t("SettingsButtonTooltip"));
        settings.Click += (_, _) => _openProviderSettings(data.Id);

        var toggle = CreateIconButton(
            data.Running ? LucideIconKind.Pause : LucideIconKind.Play,
            data.Running ? _t("PauseLabel") : _t("StartLabel"));
        toggle.Click += (_, _) =>
        {
            _toggle(data.Id);
            Reload();
        };

        // 模块总开关关闭时不允许单独启停（避免看起来点了没反应）
        if (_canToggle != null && !_canToggle())
        {
            toggle.IsEnabled = false;
            ToolTip.SetTip(toggle, _t("MonitorOffTooltip"));
        }

        var status = new TextBlock
        {
            Text = data.StatusText,
            FontSize = 9,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 64,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(status, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        right.Children.Add(dot);
        right.Children.Add(status);
        right.Children.Add(settings);
        right.Children.Add(toggle);

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(right, 2);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(right);

        return new YopetSurface
        {
            Padding = new Thickness(10, 8, 10, 8),
            Child = grid,
        };
    }

    private static TKCode.Arc.Button CreateIconButton(LucideIconKind kind, string tooltip)
    {
        var icon = new LucideIcon { Kind = kind, Size = IconGlyphSize };
        ArcTokens.Bind(icon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var button = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = icon,
            Width = IconButtonSize,
            Height = IconButtonSize,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(IconButtonRadius),
        };
        ToolTip.SetTip(button, tooltip);
        return button;
    }
}
