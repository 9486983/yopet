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

/// <summary>卡片数据：由插件提供，视图只负责渲染。</summary>
public sealed record AgentCardData(
    string Id,
    string Emoji,
    string Name,
    string Description,
    string StatusText,
    bool Running);

/// <summary>
/// Agent 钩子看板 —— 每个助手一张小卡片：名字 + 状态点 + 一行说明 + 启停/设置按钮。
/// 尺寸和额度看板保持一致（宽 300、内容区最高 228），不再用占满屏的表格弹窗。
/// </summary>
public sealed class AgentHooksView : UserControl
{
    private readonly Func<IReadOnlyList<AgentCardData>> _load;
    private readonly Action<string> _toggle;
    private readonly Action<string> _openProviderSettings;
    private readonly Func<string, string> _t;

    private readonly StackPanel _body;

    public AgentHooksView(
        Func<IReadOnlyList<AgentCardData>> load,
        Action<string> toggle,
        Action<string> openProviderSettings,
        Func<string, string> localize)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _toggle = toggle ?? throw new ArgumentNullException(nameof(toggle));
        _openProviderSettings = openProviderSettings ?? throw new ArgumentNullException(nameof(openProviderSettings));
        _t = localize ?? throw new ArgumentNullException(nameof(localize));

        Width = 300;

        _body = new StackPanel { Spacing = 8 };

        var scroll = new ScrollViewer
        {
            Content = _body,
            MaxHeight = 228,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var refresh = IconButton(LucideIconKind.RefreshCw, _t("Refresh"));
        refresh.Click += (_, _) => Reload();

        var card = new YopetDialogCard
        {
            Title = _t("ListTitle"),
            Icon = LucideIconKind.Ghost,
            Compact = true,
            Description = _t("ViewSubtitle"),
            Body = scroll,
            HeaderActions = refresh,
        };

        Content = card;
        AttachedToVisualTree += (_, _) => Reload();
    }

    private void Reload()
    {
        var items = _load();

        _body.Children.Clear();
        foreach (var item in items)
            _body.Children.Add(BuildCard(item));

        MotionKit.Reveal(_body, 6, 0);
    }

    private Control BuildCard(AgentCardData data)
    {
        // 单行卡片：图标 | 名称 + 说明 | 状态点 + 设置/启停
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = YopetIcons.Create(data.Emoji, 13, LucideIconKind.Ghost);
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

        var settings = IconButton(LucideIconKind.Settings, _t("SettingsButtonTooltip"));
        settings.Click += (_, _) => _openProviderSettings(data.Id);

        var toggle = IconButton(
            data.Running ? LucideIconKind.Pause : LucideIconKind.Play,
            data.Running ? _t("PauseLabel") : _t("StartLabel"));
        toggle.Click += (_, _) =>
        {
            _toggle(data.Id);
            Reload();
        };

        var status = new TextBlock
        {
            Text = data.StatusText,
            FontSize = 9,
            VerticalAlignment = VerticalAlignment.Center,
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

        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(grid);

        return new YopetSurface
        {
            Padding = new Thickness(10, 8, 10, 8),
            Child = stack,
        };
    }

    private static TKCode.Arc.Button IconButton(LucideIconKind kind, string tooltip)
    {
        var icon = new LucideIcon { Kind = kind, Size = 13 };
        ArcTokens.Bind(icon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var button = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = icon,
            // 方形 24×24：主题的圆角按方形算，hover 背景才是正常的圆角块而不是椭圆
            Width = 24,
            Height = 24,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            // 24px 方形 → 圆角取一半，悬浮背景是正圆而不是小方块
            CornerRadius = new CornerRadius(12),
        };
        ToolTip.SetTip(button, tooltip);
        return button;
    }
}
