using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using DeepSeekPlugin.Providers;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Animation;
using yopet.UI.Components;

namespace DeepSeekPlugin.Views;

/// <summary>
/// 额度看板 —— 每个来源一张卡片：大号主指标 + 进度条 + 分窗口用量 + 重置时间。
///
/// 视图只负责渲染，数据由插件通过 <c>load</c> 回调提供（复用同一套 Provider 查询）。
/// </summary>
public sealed class QuotaDashboardView : UserControl
{
    private readonly Func<Task<IReadOnlyList<QuotaCardData>>> _load;
    private readonly Func<string, string> _t;

    private readonly ArcDialogCard _card;
    private readonly StackPanel _body;
    private readonly TKCode.Arc.Button _refresh;
    private bool _loading;

    public QuotaDashboardView(
        Func<Task<IReadOnlyList<QuotaCardData>>> load,
        Action openSettings,
        Func<string, string> localize)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _t = localize ?? throw new ArgumentNullException(nameof(localize));

        Width = 400;

        _body = new StackPanel { Spacing = 10 };

        var scroll = new ScrollViewer
        {
            Content = _body,
            MaxHeight = 430,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        _refresh = ArcActions.Ghost(_t("Refresh"), LucideIconKind.RefreshCw);
        _refresh.Click += async (_, _) => await RefreshAsync();

        var settings = ArcActions.Secondary(
            _t("OpenSettings"), ControlSize.Small, LucideIconKind.Settings);
        settings.Click += (_, _) => openSettings();

        _card = new ArcDialogCard
        {
            Title = _t("DashboardTitle"),
            Icon = LucideIconKind.ChartColumn,
            Body = scroll,
            Actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { settings, _refresh },
            },
        };

        Content = _card;
        AttachedToVisualTree += async (_, _) => await RefreshAsync();
    }

    // ──────────────────────────────────────────────
    //  数据加载
    // ──────────────────────────────────────────────

    private async Task RefreshAsync()
    {
        if (_loading) return;
        _loading = true;
        _refresh.IsEnabled = false;
        _card.Description = _t("Refreshing");
        _body.Children.Clear();
        MotionKit.Reveal(_body, 6, 0);

        IReadOnlyList<QuotaCardData> cards;
        try
        {
            cards = await _load();
        }
        catch (Exception ex)
        {
            cards =
            [
                new QuotaCardData(
                    _t("DashboardTitle"), "⚠️", _t("StatusError"), QuotaHealth.Critical,
                    "—", "", null, Array.Empty<QuotaMetric>(), "—", ex.Message),
            ];
        }

        _body.Children.Clear();

        if (cards.Count == 0)
        {
            _body.Children.Add(new TKCode.Arc.EmptyState { Title = _t("EmptyTitle") });
            var hint = Muted(_t("EmptyHint"), 11);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            hint.Margin = new Thickness(0, -6, 0, 6);
            _body.Children.Add(hint);
        }
        else
        {
            foreach (var card in cards)
                _body.Children.Add(BuildCard(card));
        }

        _card.Description = string.Format(_t("UpdatedAt"), DateTime.Now.ToString("HH:mm"));
        MotionKit.Reveal(_body, 8, 0);

        _refresh.IsEnabled = true;
        _loading = false;
    }

    // ──────────────────────────────────────────────
    //  卡片
    // ──────────────────────────────────────────────

    private Control BuildCard(QuotaCardData data)
    {
        var surface = new ArcSurface
        {
            Padding = new Thickness(14),
            Child = new StackPanel { Spacing = 10 },
        };

        var stack = (StackPanel)surface.Child!;
        stack.Children.Add(BuildHeader(data));

        if (data.Error != null)
        {
            var error = new TextBlock
            {
                Text = data.Error,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
            };
            ArcTokens.Bind(error, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);
            stack.Children.Add(error);
            return surface;
        }

        stack.Children.Add(BuildPrimary(data));

        if (data.PrimaryPercent is { } percent)
            stack.Children.Add(BuildBar(percent, data.Health));

        if (data.Metrics.Count > 0)
            stack.Children.Add(BuildMetrics(data));

        if (!string.IsNullOrWhiteSpace(data.ResetText) && data.ResetText != "—")
        {
            var reset = Muted(string.Format(_t("ResetAt"), data.ResetText), 10);
            reset.Margin = new Thickness(0, 2, 0, 0);
            stack.Children.Add(reset);
        }

        return surface;
    }

    private Control BuildHeader(QuotaCardData data)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = YopetIcons.Create(data.Emoji, 15, LucideIconKind.Activity);
        icon.Margin = new Thickness(0, 0, 6, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var name = new TextBlock
        {
            Text = data.Service,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(name, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var chip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var dot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(dot, Border.BackgroundProperty, HealthToken(data.Health));

        var status = new TextBlock { Text = data.Status, FontSize = 10 };
        ArcTokens.Bind(status, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        chip.Children.Add(dot);
        chip.Children.Add(status);

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(name, 1);
        Grid.SetColumn(chip, 2);
        grid.Children.Add(icon);
        grid.Children.Add(name);
        grid.Children.Add(chip);
        return grid;
    }

    private Control BuildPrimary(QuotaCardData data)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

        var left = new StackPanel { Spacing = 1 };
        var value = new TextBlock
        {
            Text = data.PrimaryValue,
            // 余额可能是 "¥12.34 / $0.50"，过长时降一档字号避免换行拥挤
            FontSize = data.PrimaryValue.Length > 12 ? 19 : 26,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        ArcTokens.Bind(value, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        left.Children.Add(value);
        left.Children.Add(Muted(data.PrimaryLabel, 11));

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        if (data.PrimaryPercent is { } percent)
        {
            var remaining = new TextBlock
            {
                Text = string.Format(_t("Remaining"), Math.Clamp(100 - percent, 0, 100)),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            ArcTokens.Bind(remaining, TextBlock.ForegroundProperty, HealthToken(data.Health));
            Grid.SetColumn(remaining, 1);
            grid.Children.Add(remaining);
        }

        return grid;
    }

    /// <summary>两段式进度条：轨道 + 按健康度着色的填充。</summary>
    private static Control BuildBar(double percent, QuotaHealth health)
    {
        var used = Math.Clamp(percent, 0, 100);
        var rest = Math.Max(0.01, 100 - used);

        var grid = new Grid
        {
            Height = 6,
            ColumnDefinitions = new ColumnDefinitions(
                string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0:0.##}*,{1:0.##}*", used, rest)),
        };

        var track = new Border
        {
            CornerRadius = new CornerRadius(3),
            Height = 6,
        };
        ArcTokens.Bind(track, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        Grid.SetColumnSpan(track, 2);

        var fill = new Border
        {
            CornerRadius = new CornerRadius(3),
            Height = 6,
        };
        ArcTokens.Bind(fill, Border.BackgroundProperty, HealthToken(health));

        grid.Children.Add(track);
        grid.Children.Add(fill);
        return grid;
    }

    /// <summary>分窗口用量（滚动 / 本周）。</summary>
    private Control BuildMetrics(QuotaCardData data)
    {
        var grid = new UniformGrid
        {
            Columns = Math.Max(1, data.Metrics.Count),
            Margin = new Thickness(0, 2, 0, 0),
        };

        foreach (var metric in data.Metrics)
        {
            var item = new StackPanel { Spacing = 1 };
            item.Children.Add(Muted(metric.Label, 10));

            var value = new TextBlock
            {
                Text = string.Format(_t("PercentValue"), metric.PercentUsed),
                FontSize = 12,
                FontWeight = FontWeight.Medium,
            };
            ArcTokens.Bind(value, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
            item.Children.Add(value);

            if (!string.IsNullOrWhiteSpace(metric.ResetText))
            {
                var reset = Muted(string.Format(_t("ResetAt"), metric.ResetText), 9);
                item.Children.Add(reset);
            }

            grid.Children.Add(item);
        }

        return grid;
    }

    // ──────────────────────────────────────────────
    //  小工具
    // ──────────────────────────────────────────────

    private static TextBlock Muted(string text, double fontSize)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            TextWrapping = TextWrapping.Wrap,
        };
        ArcTokens.Bind(block, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        return block;
    }

    private static ArcDesignTokenKind HealthToken(QuotaHealth health) => health switch
    {
        QuotaHealth.Critical => ArcDesignTokenKind.Danger,
        QuotaHealth.Warning => ArcDesignTokenKind.Warning,
        QuotaHealth.Ok => ArcDesignTokenKind.Success,
        _ => ArcDesignTokenKind.TextMuted,
    };
}
