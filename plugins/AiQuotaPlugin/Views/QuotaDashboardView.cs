using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using AiQuotaPlugin.Providers;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Animation;
using yopet.UI.Components;

namespace AiQuotaPlugin.Views;

/// <summary>
/// 额度看板 —— 每个来源一张卡片：大号主指标 + 进度条 + 分窗口用量 + 重置时间。
///
/// 视图只负责渲染，数据由插件通过 <c>load</c> 回调提供（复用同一套 Provider 查询）。
/// </summary>
public sealed class QuotaDashboardView : YopetPageView
{
    private readonly Func<Task<IReadOnlyList<QuotaCardData>>> _load;
    private readonly Func<string, string> _t;
    private readonly Action? _onInitialLoadCompleted;

    private readonly YopetDialogCard _card;
    private readonly StackPanel _body;
    private readonly TKCode.Arc.Button _refresh;
    private bool _attached;
    private bool _initialLoadCompleted;
    private bool _loading;

    public QuotaDashboardView(
        Func<Task<IReadOnlyList<QuotaCardData>>> load,
        Action openSettings,
        Func<string, string> localize,
        Action? onInitialLoadCompleted = null)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _t = localize ?? throw new ArgumentNullException(nameof(localize));
        _onInitialLoadCompleted = onInitialLoadCompleted;

        _body = new StackPanel { Spacing = SectionSpacing };

        var scroll = new ScrollViewer
        {
            Content = _body,
            MaxHeight = 268,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        _refresh = CreateIconButton(LucideIconKind.RefreshCw, _t("Refresh"));
        _refresh.Click += async (_, _) => await RefreshAsync(showSkeleton: true);

        var settings = CreateIconButton(LucideIconKind.Settings, _t("OpenSettings"));
        settings.Click += (_, _) => openSettings();

        _card = new YopetDialogCard
        {
            Title = _t("DashboardTitle"),
            Icon = LucideIconKind.ChartColumn,
            Compact = true,
            Body = scroll,
            HeaderActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { settings, _refresh },
            },
        };

        Content = _card;

        AttachedToVisualTree += async (_, _) =>
        {
            _attached = true;
            await RefreshAsync(showSkeleton: true);

            // 首次数据加载完成后通知插件注册定时刷新（统一走 IPluginScheduler）
            if (_attached && !_initialLoadCompleted)
            {
                _initialLoadCompleted = true;
                _onInitialLoadCompleted?.Invoke();
            }
        };
        DetachedFromVisualTree += (_, _) => _attached = false;
    }

    // ──────────────────────────────────────────────
    //  数据加载
    // ──────────────────────────────────────────────

    /// <summary>定时刷新入口（由插件 Scheduler 经 Dispatcher 回到 UI 线程调用）：静默更新不闪骨架。</summary>
    public Task AutoRefreshAsync() =>
        _attached ? RefreshAsync(showSkeleton: false) : Task.CompletedTask;

    private async Task RefreshAsync(bool showSkeleton)
    {
        if (_loading) return;
        _loading = true;
        _refresh.IsEnabled = false;

        try
        {
            if (showSkeleton)
            {
                _card.Description = _t("Refreshing");

                // 刷新时用「同高骨架」替换现有卡片：骨架看得见，页面高度又不变
                var heights = _body.Children.OfType<Control>()
                    .Select(c => c.Bounds.Height > 1 ? c.Bounds.Height : 0)
                    .Where(h => h > 0)
                    .ToArray();

                _body.Children.Clear();
                _body.Children.Add(heights.Length > 0
                    ? SkeletonPlaceholder.Cards(heights)
                    : SkeletonPlaceholder.Cards(86, 136));
            }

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

            // 页面已关闭时不再更新已释放的可视树
            if (!_attached) return;

            _body.Children.Clear();

            if (cards.Count == 0)
            {
                _body.Children.Add(new TKCode.Arc.EmptyState { Title = _t("EmptyTitle") });
                var hint = Muted(_t("EmptyHint"), 10);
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
        }
        finally
        {
            _refresh.IsEnabled = true;
            _loading = false;
        }
    }

    // ──────────────────────────────────────────────
    //  卡片
    // ──────────────────────────────────────────────

    private Control BuildCard(QuotaCardData data)
    {
        var surface = new YopetSurface
        {
            Padding = new Thickness(10, 9, 10, 9),
            Child = new StackPanel { Spacing = 7 },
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

        return surface;
    }

    private Control BuildHeader(QuotaCardData data)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = YopetIcons.Create(data.Emoji, 13, LucideIconKind.Activity);
        icon.Margin = new Thickness(0, 0, 5, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var name = new TextBlock
        {
            Text = data.Service,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(name, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var chip = new StackPanel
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
        };
        ArcTokens.Bind(dot, Border.BackgroundProperty, HealthToken(data.Health));

        var status = new TextBlock { Text = data.Status, FontSize = 9 };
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
            FontSize = data.PrimaryValue.Length > 12 ? 15 : 21,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        ArcTokens.Bind(value, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        left.Children.Add(value);
        left.Children.Add(Muted(data.PrimaryLabel, 10));

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        if (data.PrimaryPercent is { } percent)
        {
            var right = new StackPanel
            {
                Spacing = 1,
                VerticalAlignment = VerticalAlignment.Bottom,
            };

            var remaining = new TextBlock
            {
                Text = string.Format(_t("Remaining"), Math.Clamp(100 - percent, 0, 100)),
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            ArcTokens.Bind(remaining, TextBlock.ForegroundProperty, HealthToken(data.Health));
            right.Children.Add(remaining);

            // 顶部显示「本月」的重置时间（卡片级 ResetText），指标行各显示自己的
            if (!string.IsNullOrWhiteSpace(data.ResetText) && data.ResetText != "—")
            {
                var topReset = Muted(data.ResetText, 9);
                topReset.HorizontalAlignment = HorizontalAlignment.Right;
                ToolTip.SetTip(topReset, string.Format(_t("ResetAt"), data.ResetText));
                right.Children.Add(topReset);
            }

            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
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
            Height = 4,
            ColumnDefinitions = new ColumnDefinitions(
                string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0:0.##}*,{1:0.##}*", used, rest)),
        };

        var track = new Border
        {
            CornerRadius = new CornerRadius(2),
            Height = 4,
        };
        ArcTokens.Bind(track, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        Grid.SetColumnSpan(track, 2);

        var fill = new Border
        {
            CornerRadius = new CornerRadius(2),
            Height = 4,
        };
        ArcTokens.Bind(fill, Border.BackgroundProperty, HealthToken(health));

        grid.Children.Add(track);
        grid.Children.Add(fill);
        return grid;
    }

    /// <summary>分窗口用量（滚动 / 本周）。</summary>
    private Control BuildMetrics(QuotaCardData data)
    {
        // 所有行共用一个 Grid：时间列是同一条「自动宽度」列，起点自然对齐成一条竖线
        var grid = new Grid
        {
            Margin = new Thickness(0, 2, 0, 0),
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions(),
        };

        for (var i = 0; i < data.Metrics.Count; i++)
        {
            var metric = data.Metrics[i];
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            var left = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 2),
            };

            var label = Muted(metric.Label, 9);
            label.TextWrapping = TextWrapping.NoWrap;
            left.Children.Add(label);

            var value = new TextBlock
            {
                Text = string.Format(_t("PercentValue"), metric.PercentUsed),
                FontSize = 10,
                FontWeight = FontWeight.Medium,
            };
            ArcTokens.Bind(value, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
            left.Children.Add(value);

            Grid.SetColumn(left, 0);
            Grid.SetRow(left, i);
            grid.Children.Add(left);

            var reset = Muted(metric.ResetText ?? string.Empty, 9);
            reset.TextWrapping = TextWrapping.NoWrap;
            reset.VerticalAlignment = VerticalAlignment.Center;
            // 时间统一从这个列起点开始写，纵向看是一条直线
            reset.HorizontalAlignment = HorizontalAlignment.Left;
            reset.Margin = new Thickness(12, 0, 0, 2);
            if (!string.IsNullOrWhiteSpace(metric.ResetText))
                ToolTip.SetTip(reset, string.Format(_t("ResetAt"), metric.ResetText));

            Grid.SetColumn(reset, 1);
            Grid.SetRow(reset, i);
            grid.Children.Add(reset);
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
