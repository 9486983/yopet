using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using AgentHooksPlugin.Views;
using AgentHubPlugin.Modules;
using AiQuotaPlugin.Providers;
using AiQuotaPlugin.Views;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Animation;
using yopet.UI.Components;

namespace AgentHubPlugin.Views;

/// <summary>Agent 中心的页签（右键「额度看板」入口可直接定位到 Quota 页签）。</summary>
public enum HubTab
{
    Overview,
    Quota,
    Mcp,
}

/// <summary>
/// 「Agent 中心」主页面 —— 一个入口、三个页签：
/// <list type="bullet">
/// <item>概览：Agent 活动（逐个启停/设置）+ 订阅摘要 + MCP 开关，一页看完常用的东西；</item>
/// <item>订阅：完整额度卡片（主指标、进度条、分窗口用量、重置时间）；</item>
/// <item>MCP：服务状态、地址复制、开关、可用工具。</item>
/// </list>
/// 视图只负责渲染；状态与动作全部来自 <see cref="AgentHubPlugin"/> 传入的回调。
/// </summary>
public sealed class AgentHubView : YopetPageView
{
    private readonly Func<string, string> _t;
    private readonly Func<string, string> _quotaT;
    private readonly Func<IReadOnlyList<AgentCardData>> _loadAgents;
    private readonly Func<bool> _isHooksEnabled;
    private readonly Action? _refreshAgents;
    private readonly Func<Task<IReadOnlyList<QuotaCardData>>> _loadQuota;
    private readonly Action _openQuotaSettings;
    private readonly Func<AgentHubMcpStatus> _getMcpStatus;
    private readonly Func<bool, Task> _setMcpEnabled;
    private readonly Action _openHubSettings;
    private readonly Action? _onInitialLoadCompleted;

    // ── 外壳 ──
    private readonly YopetDialogCard _card;
    private readonly SegmentedControl _segments;
    private readonly ContentControl _contentHost;
    private readonly TKCode.Arc.Button _settingsButton;
    private readonly TKCode.Arc.Button _refreshButton;

    // ── 概览 ──
    private readonly StackPanel _overviewRoot;
    private readonly TextBlock _agentsHeader;
    private readonly TextBlock _hooksHint;
    private readonly TextBlock _agentsEmptyHint;
    private readonly AgentListView _agentList;
    private readonly StackPanel _quotaSummaryBody;
    private readonly StackPanel _mcpOverviewHost;

    // ── 订阅 ──
    private readonly StackPanel _quotaRoot;
    private readonly StackPanel _quotaCardsBody;

    // ── MCP ──
    private readonly StackPanel _mcpRoot;
    private readonly StackPanel _mcpBody;

    // ── 状态 ──
    private HubTab _tab = HubTab.Overview;
    private bool _attached;
    private bool _initialLoadCompleted;
    private bool _quotaLoading;
    private bool _mcpBusy;
    private IReadOnlyList<QuotaCardData>? _quotaCards;
    private string? _quotaUpdatedAt;

    private static int TabToIndex(HubTab tab) => tab switch
    {
        HubTab.Quota => 1,
        HubTab.Mcp => 2,
        _ => 0,
    };

    private static HubTab IndexToTab(int index) => index switch
    {
        1 => HubTab.Quota,
        2 => HubTab.Mcp,
        _ => HubTab.Overview,
    };

    public AgentHubView(
        Func<string, string> localize,
        Func<string, string> hooksLocalize,
        Func<string, string> quotaLocalize,
        Func<IReadOnlyList<AgentCardData>> loadAgents,
        Action<string> toggleAgent,
        Action<string> openAgentSettings,
        Func<bool> isHooksEnabled,
        Action? refreshAgents,
        Func<Task<IReadOnlyList<QuotaCardData>>> loadQuota,
        Action openQuotaSettings,
        Func<AgentHubMcpStatus> getMcpStatus,
        Func<bool, Task> setMcpEnabled,
        Action openHubSettings,
        Action? onInitialLoadCompleted = null,
        HubTab initialTab = HubTab.Overview)
    {
        _t = localize ?? throw new ArgumentNullException(nameof(localize));
        _quotaT = quotaLocalize ?? throw new ArgumentNullException(nameof(quotaLocalize));
        _loadAgents = loadAgents ?? throw new ArgumentNullException(nameof(loadAgents));
        _isHooksEnabled = isHooksEnabled ?? throw new ArgumentNullException(nameof(isHooksEnabled));
        _refreshAgents = refreshAgents;
        _loadQuota = loadQuota ?? throw new ArgumentNullException(nameof(loadQuota));
        _openQuotaSettings = openQuotaSettings ?? throw new ArgumentNullException(nameof(openQuotaSettings));
        _getMcpStatus = getMcpStatus ?? throw new ArgumentNullException(nameof(getMcpStatus));
        _setMcpEnabled = setMcpEnabled ?? throw new ArgumentNullException(nameof(setMcpEnabled));
        _openHubSettings = openHubSettings ?? throw new ArgumentNullException(nameof(openHubSettings));
        _onInitialLoadCompleted = onInitialLoadCompleted;

        // ── 页签切换条 ──
        _segments = new SegmentedControl { HorizontalAlignment = HorizontalAlignment.Stretch };
        _segments.ItemsSource = new[]
        {
            new SegmentedOption("overview", _t("TabOverview")),
            new SegmentedOption("quota", _t("TabQuota")),
            new SegmentedOption("mcp", _t("TabMcp")),
        };
        _tab = initialTab;
        _segments.SelectedIndex = TabToIndex(initialTab);
        _segments.SelectionChanged += (_, _) =>
        {
            var tab = IndexToTab(_segments.SelectedIndex);
            if (tab == _tab) return;
            _tab = tab;
            ShowTab();
        };

        _contentHost = new ContentControl { HorizontalAlignment = HorizontalAlignment.Stretch };

        // ── 概览：Agent 活动 + 订阅摘要 + MCP 开关 ──
        _agentList = new AgentListView(loadAgents, toggleAgent, openAgentSettings, hooksLocalize, isHooksEnabled);
        _agentsHeader = SectionLabel("");
        _hooksHint = Muted(_t("HooksDisabledHint"), 9);
        _hooksHint.IsVisible = false;
        _agentsEmptyHint = Muted(_t("AgentsEmptyHint"), 10);
        _agentsEmptyHint.IsVisible = false;

        var agentsBlock = new StackPanel { Spacing = 2 };
        agentsBlock.Children.Add(_agentsHeader);
        agentsBlock.Children.Add(_hooksHint);
        agentsBlock.Children.Add(_agentsEmptyHint);
        agentsBlock.Children.Add(_agentList);

        _quotaSummaryBody = new StackPanel { Spacing = 4 };
        _mcpOverviewHost = new StackPanel { Spacing = 4 };

        _overviewRoot = new StackPanel { Spacing = 8 };
        _overviewRoot.Children.Add(agentsBlock);
        _overviewRoot.Children.Add(BuildSectionHeader(_t("SectionQuota"),
            () => SwitchToTab(HubTab.Quota), _t("QuotaOpenTip")));
        _overviewRoot.Children.Add(_quotaSummaryBody);
        _overviewRoot.Children.Add(BuildSectionHeader(_t("SectionMcp"),
            () => SwitchToTab(HubTab.Mcp), _t("McpOpenTip")));
        _overviewRoot.Children.Add(_mcpOverviewHost);

        // ── 订阅：完整额度卡片 ──
        _quotaCardsBody = new StackPanel { Spacing = SectionSpacing };
        _quotaRoot = new StackPanel { Spacing = SectionSpacing };
        _quotaRoot.Children.Add(_quotaCardsBody);

        // ── MCP：状态 / 地址 / 开关 / 工具 ──
        _mcpBody = new StackPanel { Spacing = 8 };
        _mcpRoot = _mcpBody;

        // ── 标题行操作：设置（随页签变化）+ 刷新 ──
        _settingsButton = CreateIconButton(LucideIconKind.Settings, _t("SettingsTip"));
        _settingsButton.Click += (_, _) =>
        {
            if (_tab == HubTab.Quota) _openQuotaSettings();
            else _openHubSettings();
        };

        _refreshButton = CreateIconButton(LucideIconKind.RefreshCw, _t("RefreshTip"));
        _refreshButton.Click += async (_, _) => await RefreshAllAsync(showSkeleton: true);

        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { _settingsButton, _refreshButton },
        };

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(_segments);
        body.Children.Add(new ScrollViewer
        {
            Content = _contentHost,
            MaxHeight = 320,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });

        _card = new YopetDialogCard
        {
            Title = _t("ViewTitle"),
            Icon = LucideIconKind.Bot,
            Compact = true,
            Body = body,
            HeaderActions = headerActions,
        };
        Content = _card;

        ShowTab();

        AttachedToVisualTree += async (_, _) =>
        {
            _attached = true;
            ReloadAgents();
            RenderMcp();
            RenderQuotaSummary();
            RenderQuotaCards();
            UpdateChrome();

            await RefreshQuotaAsync(showSkeleton: _tab == HubTab.Quota);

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
    //  对外：定时静默刷新
    // ──────────────────────────────────────────────

    /// <summary>定时刷新入口（由插件 Scheduler 经 Dispatcher 回到 UI 线程调用）：静默更新不闪骨架。</summary>
    public Task AutoRefreshAsync() =>
        _attached ? RefreshQuotaAsync(showSkeleton: false) : Task.CompletedTask;

    // ──────────────────────────────────────────────
    //  页签与外壳
    // ──────────────────────────────────────────────

    private void SwitchToTab(HubTab tab)
    {
        if (_tab == tab) return;
        _segments.SelectedIndex = tab switch
        {
            HubTab.Quota => 1,
            HubTab.Mcp => 2,
            _ => 0,
        };
    }

    private void ShowTab()
    {
        _contentHost.Content = _tab switch
        {
            HubTab.Quota => _quotaRoot,
            HubTab.Mcp => _mcpRoot,
            _ => _overviewRoot,
        };

        if (_tab == HubTab.Quota && _quotaCards == null)
            RenderQuotaCards();
        if (_tab == HubTab.Quota && _quotaCards != null)
            MotionKit.Reveal(_quotaCardsBody, 8, 0);

        UpdateChrome();
    }

    private void UpdateChrome()
    {
        switch (_tab)
        {
            case HubTab.Quota:
                _card.Description = _quotaUpdatedAt != null
                    ? string.Format(_quotaT("UpdatedAt"), _quotaUpdatedAt)
                    : _t("SubQuota");
                ToolTip.SetTip(_settingsButton, _quotaT("OpenSettings"));
                break;
            case HubTab.Mcp:
                _card.Description = _t("SubMcp");
                ToolTip.SetTip(_settingsButton, _t("SettingsTip"));
                break;
            default:
                _card.Description = _t("SubOverview");
                ToolTip.SetTip(_settingsButton, _t("SettingsTip"));
                break;
        }
    }

    private async Task RefreshAllAsync(bool showSkeleton)
    {
        ReloadAgents();
        RenderMcp();
        await RefreshQuotaAsync(showSkeleton);
    }

    // ──────────────────────────────────────────────
    //  Agent 活动
    // ──────────────────────────────────────────────

    private void ReloadAgents()
    {
        // 重新探测本机 Agent 安装状态（装了/卸了都无需重启）
        _refreshAgents?.Invoke();

        var cards = _loadAgents();
        _agentList.Reload();

        // 一个已安装的 Agent 都没有时不再显示「0/0 运行中」，改成提示下一步
        _agentsHeader.Text = cards.Count == 0
            ? _t("SectionAgents")
            : string.Format(_t("AgentsSectionFmt"), cards.Count(card => card.Running), cards.Count);
        _agentList.IsVisible = cards.Count > 0;
        _agentsEmptyHint.IsVisible = cards.Count == 0;
        _hooksHint.IsVisible = !_isHooksEnabled();
    }

    // ──────────────────────────────────────────────
    //  订阅额度
    // ──────────────────────────────────────────────

    private async Task RefreshQuotaAsync(bool showSkeleton)
    {
        if (_quotaLoading) return;
        _quotaLoading = true;
        _refreshButton.IsEnabled = false;

        try
        {
            if (showSkeleton && _tab == HubTab.Quota)
            {
                // 刷新时用「同高骨架」替换现有卡片：骨架看得见，页面高度又不变
                var heights = _quotaCardsBody.Children.OfType<Control>()
                    .Select(child => child.Bounds.Height > 1 ? child.Bounds.Height : 0)
                    .Where(height => height > 0)
                    .ToArray();

                _quotaCardsBody.Children.Clear();
                _quotaCardsBody.Children.Add(heights.Length > 0
                    ? SkeletonPlaceholder.Cards(heights)
                    : SkeletonPlaceholder.Cards(86, 136));
            }
            else if (_quotaCards == null)
            {
                RenderQuotaSummary();
            }

            IReadOnlyList<QuotaCardData> cards;
            try
            {
                cards = await _loadQuota();
            }
            catch (Exception ex)
            {
                cards =
                [
                    new QuotaCardData(
                        _t("SectionQuota"), "⚠️", _quotaT("StatusError"), QuotaHealth.Critical,
                        "—", "", null, Array.Empty<QuotaMetric>(), "—", ex.Message),
                ];
            }

            // 页面已关闭时不再更新已释放的可视树
            if (!_attached) return;

            _quotaCards = cards;
            _quotaUpdatedAt = DateTime.Now.ToString("HH:mm");
            RenderQuotaSummary();
            RenderQuotaCards();
            UpdateChrome();
        }
        finally
        {
            _refreshButton.IsEnabled = true;
            _quotaLoading = false;
        }
    }

    /// <summary>概览里的订阅摘要：一行一个来源（服务名 + 主指标 + 状态点）。</summary>
    private void RenderQuotaSummary()
    {
        _quotaSummaryBody.Children.Clear();

        var cards = _quotaCards;
        if (cards == null)
        {
            _quotaSummaryBody.Children.Add(new TKCode.Arc.Skeleton
            {
                IsLoading = true,
                Lines = 2,
                IsAvatarVisible = true,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            });
            return;
        }

        if (cards.Count == 0)
        {
            var hint = Muted(_t("QuotaEmptyOverviewHint"), 10);
            hint.Margin = new Thickness(2, 0, 0, 0);
            _quotaSummaryBody.Children.Add(hint);
            return;
        }

        foreach (var card in cards)
            _quotaSummaryBody.Children.Add(QuotaCardFactory.BuildCompactRow(card, _quotaT));
    }

    /// <summary>订阅页签里的完整卡片（含空状态与未加载时的骨架）。</summary>
    private void RenderQuotaCards()
    {
        _quotaCardsBody.Children.Clear();

        var cards = _quotaCards;
        if (cards == null)
        {
            _quotaCardsBody.Children.Add(SkeletonPlaceholder.Cards(86, 136));
            return;
        }

        if (cards.Count == 0)
        {
            _quotaCardsBody.Children.Add(new TKCode.Arc.EmptyState { Title = _quotaT("EmptyTitle") });
            var hint = Muted(_quotaT("EmptyHint"), 10);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            hint.Margin = new Thickness(0, -6, 0, 6);
            _quotaCardsBody.Children.Add(hint);
            return;
        }

        foreach (var card in cards)
            _quotaCardsBody.Children.Add(QuotaCardFactory.BuildCard(card, _quotaT));

        MotionKit.Reveal(_quotaCardsBody, 8, 0);
    }

    // ──────────────────────────────────────────────
    //  MCP 服务
    // ──────────────────────────────────────────────

    private void RenderMcp()
    {
        var status = _getMcpStatus();

        _mcpOverviewHost.Children.Clear();
        _mcpOverviewHost.Children.Add(BuildMcpOverviewRow(status));

        _mcpBody.Children.Clear();
        _mcpBody.Children.Add(BuildMcpDetail(status));
    }

    private Control BuildMcpOverviewRow(AgentHubMcpStatus status)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var icon = YopetIcons.Create("🔌", 12, LucideIconKind.Plug);
        icon.Margin = new Thickness(0, 0, 6, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = McpStatusTitle(status),
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(title, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var sub = new TextBlock
        {
            Text = status.Error != null && status.Enabled
                ? status.Error
                : $"http://127.0.0.1:{status.Port}/mcp",
            FontSize = 9,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(sub, TextBlock.ForegroundProperty,
            status.Error != null && status.Enabled ? ArcDesignTokenKind.Danger : ArcDesignTokenKind.TextMuted);

        text.Children.Add(title);
        text.Children.Add(sub);

        var toggle = new TKCode.Arc.Switch
        {
            IsChecked = status.Enabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(toggle, _t("McpSwitchTip"));
        toggle.IsCheckedChanged += async (_, _) => await OnMcpSwitchToggledAsync(toggle);

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(toggle, 2);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(toggle);

        return new YopetSurface
        {
            Padding = new Thickness(10, 8, 10, 8),
            Child = grid,
        };
    }

    private Control BuildMcpDetail(AgentHubMcpStatus status)
    {
        var panel = new StackPanel { Spacing = 8 };

        // ── 状态卡片：状态点 + 状态文字 + 地址 + 复制 ──
        var dot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        ArcTokens.Bind(dot, Border.BackgroundProperty, McpStatusToken(status));

        var statusText = new TextBlock
        {
            Text = McpStatusTitle(status),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(statusText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var copyButton = CreateIconButton(LucideIconKind.Copy, _t("McpCopyTip"));
        copyButton.HorizontalAlignment = HorizontalAlignment.Right;

        var copied = Muted(_t("Copied"), 9);
        copied.IsVisible = false;
        copied.VerticalAlignment = VerticalAlignment.Center;
        copied.Margin = new Thickness(0, 0, 4, 0);

        copyButton.Click += async (_, _) =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;
            await clipboard.SetTextAsync($"http://127.0.0.1:{status.Port}/mcp");
            copied.IsVisible = true;
            await Task.Delay(1500);
            copied.IsVisible = false;
        };

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        Grid.SetColumn(dot, 0);
        Grid.SetColumn(statusText, 1);
        Grid.SetColumn(copied, 2);
        Grid.SetColumn(copyButton, 3);
        top.Children.Add(dot);
        top.Children.Add(statusText);
        top.Children.Add(copied);
        top.Children.Add(copyButton);

        var endpoint = new TextBlock
        {
            Text = $"http://127.0.0.1:{status.Port}/mcp",
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(12, 6, 0, 0),
        };
        ArcTokens.Bind(endpoint, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var stack = new StackPanel();
        stack.Children.Add(top);
        stack.Children.Add(endpoint);

        if (status.Error != null && status.Enabled)
        {
            var error = Muted(string.Format(_t("McpFailedFmt"), status.Error), 10);
            error.Margin = new Thickness(12, 4, 0, 0);
            ArcTokens.Bind(error, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);
            stack.Children.Add(error);
        }

        panel.Children.Add(new YopetSurface
        {
            Padding = new Thickness(10, 9, 10, 9),
            Child = stack,
        });

        // ── 开关 ──
        var toggle = new TKCode.Arc.Switch
        {
            Content = _t("McpSwitchLabel"),
            IsChecked = status.Enabled,
        };
        toggle.IsCheckedChanged += async (_, _) => await OnMcpSwitchToggledAsync(toggle);
        panel.Children.Add(toggle);

        // ── 说明 ──
        panel.Children.Add(Muted(status.Enabled ? _t("McpEndpointHint") : _t("McpDisabledHint"), 10));

        // ── 工具列表 ──
        panel.Children.Add(SectionLabel(_t("McpToolsLabel")));
        panel.Children.Add(Muted(_t("McpToolsList"), 10, wrap: true));
        panel.Children.Add(Muted(_t("McpToolsHint"), 9, wrap: true));

        return panel;
    }

    private async Task OnMcpSwitchToggledAsync(TKCode.Arc.Switch toggle)
    {
        if (_mcpBusy) return;
        _mcpBusy = true;
        try
        {
            await _setMcpEnabled(toggle.IsChecked == true);
        }
        finally
        {
            _mcpBusy = false;
            RenderMcp();
        }
    }

    private string McpStatusTitle(AgentHubMcpStatus status)
    {
        if (!status.Enabled) return _t("McpStopped");
        if (status.Error != null) return _t("McpFailedShort");
        if (status.Running) return string.Format(_t("McpRunningFmt"), status.Port);
        return _t("McpNotRunning");
    }

    private static ArcDesignTokenKind McpStatusToken(AgentHubMcpStatus status)
    {
        if (!status.Enabled) return ArcDesignTokenKind.TextMuted;
        if (status.Error != null) return ArcDesignTokenKind.Danger;
        return status.Running ? ArcDesignTokenKind.Success : ArcDesignTokenKind.TextMuted;
    }

    // ──────────────────────────────────────────────
    //  小工具
    // ──────────────────────────────────────────────

    private static Control BuildSectionHeader(string text, Action onOpen, string openTooltip)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var label = SectionLabel(text);
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        var open = CreateIconButton(LucideIconKind.ChevronRight, openTooltip);
        open.HorizontalAlignment = HorizontalAlignment.Right;
        open.Click += (_, _) => onOpen();
        Grid.SetColumn(open, 1);
        grid.Children.Add(open);

        return grid;
    }

    private static TextBlock SectionLabel(string text)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(label, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        return label;
    }

    private static TextBlock Muted(string text, double fontSize, bool wrap = true)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        ArcTokens.Bind(block, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        return block;
    }
}
