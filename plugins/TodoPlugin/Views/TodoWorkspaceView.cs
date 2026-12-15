using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using TodoPlugin.Workspace;
using yopet.UI.Components;

namespace TodoPlugin.Views;

/// <summary>
/// 待办工作区大页面（从待办看板右上角放大进入）：
/// 左侧是「票据 + 尚未关联的独立邮件」混合列表，右侧是选中项的详细内容。
/// 以 Azure DevOps 票据为准；邮件一旦关联到票据就挂在票据下，不再单独占一行。
/// </summary>
public sealed class TodoWorkspaceView : UserControl, IDialogPage
{
    private const double PanelWidth = 1120;
    private const double PanelHeight = 720;

    private readonly Func<WorkspaceSnapshot> _load;
    private readonly Func<string, string> _t;
    private readonly Func<Task> _sync;
    private readonly Func<string, Task> _openUrl;
    private readonly Func<Task> _collapse;

    private readonly StackPanel _headerActions;
    private readonly TKCode.Arc.Button _syncButton;
    private readonly TKCode.Arc.Button _collapseButton;
    private readonly Grid _statsGrid;
    private readonly TextBlock _syncInfo;
    private readonly TKCode.Arc.SearchField _search;
    private readonly TKCode.Arc.SegmentedControl _segments;
    private readonly StackPanel _listPanel;
    private readonly ContentControl _detailHost;

    private WorkspaceSnapshot _snapshot = WorkspaceSnapshot.Empty;
    private string _filter = "all";
    private string _query = "";
    private string? _selectedKey;
    private bool _syncing;

    public TodoWorkspaceView(
        Func<WorkspaceSnapshot> load,
        Func<string, string> localize,
        Func<Task> sync,
        Func<string, Task> openUrl,
        Func<Task> collapse)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _t = localize ?? throw new ArgumentNullException(nameof(localize));
        _sync = sync ?? throw new ArgumentNullException(nameof(sync));
        _openUrl = openUrl ?? throw new ArgumentNullException(nameof(openUrl));
        _collapse = collapse ?? throw new ArgumentNullException(nameof(collapse));

        // ── 右侧详情容器 ──
        _detailHost = new ContentControl
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        var detailFrame = new Border
        {
            Padding = new Thickness(16),
            BorderThickness = new Thickness(1),
            Child = _detailHost,
        };
        ArcTokens.Bind(detailFrame, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(detailFrame, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        detailFrame.BindCornerRadius(ArcDesignTokenKind.RadiusPanel);

        // ── 左侧：统计 / 搜索 / 筛选 / 列表 ──
        _statsGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*"),
            ColumnSpacing = 6,
        };

        _syncInfo = WorkspaceUi.Text(_t("WorkspaceNeverSynced"), ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS);

        _search = new SearchField
        {
            Placeholder = _t("WorkspaceSearchPlaceholder"),
            ClearText = _t("ClearSearch"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _search.TextChanged += (_, _) =>
        {
            _query = (_search.Text ?? "").Trim();
            RenderList();
        };

        _segments = new SegmentedControl
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _segments.SelectionChanged += (_, _) =>
        {
            _filter = _segments.SelectedIndex switch
            {
                1 => "tickets",
                2 => "emails",
                3 => "mine",
                _ => "all",
            };
            RenderList();
        };

        _listPanel = new StackPanel { Spacing = 6 };

        var listScroll = new ScrollArea
        {
            Content = _listPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 2, 0, 0),
            Padding = new Thickness(0, 0, 4, 0),
        };

        var left = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*"),
            RowSpacing = 8,
        };
        Grid.SetRow(_statsGrid, 0);
        Grid.SetRow(_syncInfo, 1);
        Grid.SetRow(_search, 2);
        Grid.SetRow(_segments, 3);
        Grid.SetRow(listScroll, 4);
        left.Children.Add(_statsGrid);
        left.Children.Add(_syncInfo);
        left.Children.Add(_search);
        left.Children.Add(_segments);
        left.Children.Add(listScroll);

        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("392,*"),
            ColumnSpacing = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(detailFrame, 1);
        root.Children.Add(left);
        root.Children.Add(detailFrame);

        Content = root;

        // ── 标题行右侧操作：收起回列表 + 立即同步 ──
        _headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _collapseButton = BuildGhostIconButton(LucideIconKind.Minimize2, _t("CollapseToBoard"));
        _collapseButton.Click += async (_, _) =>
        {
            CloseSelf();
            await _collapse();
        };
        _headerActions.Children.Add(_collapseButton);

        _syncButton = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Height = 24,
            MinHeight = 0,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(12),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    WorkspaceUi.Icon(LucideIconKind.RefreshCw, 12, ArcDesignTokenKind.TextSecondary),
                    WorkspaceUi.Text(_t("SyncNow"), ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeXS),
                },
            },
        };
        ToolTip.SetTip(_syncButton, _t("SyncNowTip"));
        _syncButton.Click += async (_, _) => await SyncAsync();
        _headerActions.Children.Add(_syncButton);

        AttachedToVisualTree += (_, _) => Reload();
    }

    // ── IDialogPage：由宿主 DialogPageHost 提供统一外壳 ──

    public double? PreferredWidth => PanelWidth;

    public double? PreferredHeight => PanelHeight;

    public LucideIconKind? Icon => LucideIconKind.ListTodo;

    public string? Description => _t("WorkspaceDesc");

    public Control? HeaderActions => _headerActions;

    public bool IsOpen => TopLevel.GetTopLevel(this) is not null;

    public void Reload()
    {
        _snapshot = _load();
        RenderStats();
        RenderSegments();
        RenderSyncInfo();

        if (_selectedKey is null || _snapshot.Find(_selectedKey) is null)
            _selectedKey = VisibleEntries().FirstOrDefault()?.Key;

        RenderList();
        RenderDetail();
    }

    private async Task SyncAsync()
    {
        if (_syncing) return;
        _syncing = true;
        _syncButton.IsLoading = true;
        _syncButton.IsEnabled = false;
        try
        {
            await _sync();
            Reload();
        }
        finally
        {
            _syncing = false;
            _syncButton.IsLoading = false;
            _syncButton.IsEnabled = true;
        }
    }

    private void RenderStats()
    {
        _statsGrid.Children.Clear();
        var tiles = new[]
        {
            (_snapshot.TicketCount, _t("StatTickets"), ArcDesignTokenKind.Accent),
            (_snapshot.MineCount, _t("StatMine"), ArcDesignTokenKind.Warning),
            (_snapshot.StandaloneEmailCount, _t("StatEmails"), ArcDesignTokenKind.TextSecondary),
            (_snapshot.LinkedEmailCount, _t("StatLinked"), ArcDesignTokenKind.Success),
        };

        for (var i = 0; i < tiles.Length; i++)
        {
            var tile = BuildStatTile(tiles[i].Item1, tiles[i].Item2, tiles[i].Item3);
            Grid.SetColumn(tile, i);
            _statsGrid.Children.Add(tile);
        }
    }

    private static Control BuildStatTile(int value, string label, ArcDesignTokenKind accent)
    {
        var stack = new StackPanel { Spacing = 1 };
        var number = WorkspaceUi.Text(value.ToString(), ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeLG, semibold: true);
        var caption = WorkspaceUi.Text(label, ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS);
        stack.Children.Add(number);
        stack.Children.Add(caption);

        var tile = new Border
        {
            Padding = new Thickness(9, 6, 9, 6),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
        ArcTokens.Bind(tile, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(tile, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        tile.BindCornerRadius(ArcDesignTokenKind.RadiusControl);
        _ = accent;
        return tile;
    }

    private void RenderSyncInfo()
    {
        if (_snapshot.LastSyncAt is { } time)
        {
            _syncInfo.Text = string.Format(_t("WorkspaceLastSyncFmt"), WorkspaceUi.FormatTime(time, "yyyy-MM-dd HH:mm"));
            ToolTip.SetTip(_syncInfo, string.IsNullOrWhiteSpace(_snapshot.LastNote) ? null : _snapshot.LastNote);
        }
        else
        {
            _syncInfo.Text = _t("WorkspaceNeverSynced");
            ToolTip.SetTip(_syncInfo, null);
        }
    }

    private void RenderSegments()
    {
        var index = _segments.SelectedIndex;
        _segments.ItemsSource = new[]
        {
            new SegmentedOption("all", string.Format(_t("WorkspaceSegmentAllFmt"), _snapshot.Entries.Count(entry => entry.IsTicket || !entry.IsTicket && entry.Email is not null && !entry.IsClosed))),
            new SegmentedOption("tickets", string.Format(_t("WorkspaceSegmentTicketsFmt"), _snapshot.TicketCount)),
            new SegmentedOption("emails", string.Format(_t("WorkspaceSegmentEmailsFmt"), _snapshot.StandaloneEmailCount)),
            new SegmentedOption("mine", string.Format(_t("WorkspaceSegmentMineFmt"), _snapshot.MineCount)),
        };
        _segments.SelectedIndex = index < 0 ? 0 : Math.Min(index, 3);
    }

    private IReadOnlyList<WorkspaceEntry> VisibleEntries()
    {
        IEnumerable<WorkspaceEntry> items = _snapshot.Entries;

        items = _filter switch
        {
            "tickets" => items.Where(entry => entry.IsTicket),
            "emails" => items.Where(entry => !entry.IsTicket),
            "mine" => items.Where(entry => entry.IsTicket && entry.IsMine),
            _ => items,
        };

        if (_query.Length > 0)
        {
            var query = _query;
            items = items.Where(entry => Matches(entry, query));
        }

        return items.ToList();
    }

    private static bool Matches(WorkspaceEntry entry, string query)
    {
        bool Has(string? text) => !string.IsNullOrWhiteSpace(text)
                                  && text.Contains(query, StringComparison.OrdinalIgnoreCase);

        if (entry.Ticket is { } ticket)
        {
            if (Has(ticket.Title) || Has(ticket.WorkItemType) || Has(ticket.State) || Has(ticket.AssignedTo)
                || Has("#" + ticket.Id) || Has(ticket.Id.ToString()) || Has(ticket.AreaPath)
                || ticket.Tags.Any(Has) || entry.LinkedEmails.Any(email => EmailMatches(email, query, Has)))
                return true;
        }

        if (entry.Email is { } email && EmailMatches(email, query, Has)) return true;
        return false;
    }

    private static bool EmailMatches(WorkspaceEmail email, string query, Func<string, bool> has) =>
        has(email.Subject) || has(email.From) || has(email.FromAddress) || has(email.SummaryText)
        || has(email.Action) || has(email.TodoTitle) || has(email.Category) || email.Tags.Any(has)
        || (email.Body ?? "").Contains(query, StringComparison.OrdinalIgnoreCase);

    private void RenderList()
    {
        _listPanel.Children.Clear();
        var entries = VisibleEntries();

        if (entries.Count == 0)
        {
            var empty = new TKCode.Arc.EmptyState
            {
                Title = _snapshot.Entries.Count == 0 ? _t("WorkspaceEmptyTitle") : _t("WorkspaceNoMatchTitle"),
                Description = _snapshot.Entries.Count == 0 ? _t("WorkspaceEmptyDesc") : _t("WorkspaceNoMatchDesc"),
                Margin = new Thickness(0, 30, 0, 0),
            };
            _listPanel.Children.Add(empty);
            return;
        }

        foreach (var entry in entries)
        {
            _listPanel.Children.Add(new WorkspaceEntryCard(
                entry,
                _t,
                selected: string.Equals(entry.Key, _selectedKey, StringComparison.Ordinal),
                onSelect: SelectEntry));
        }
    }

    private void SelectEntry(string key)
    {
        if (string.Equals(_selectedKey, key, StringComparison.Ordinal)) return;
        _selectedKey = key;
        RenderList();
        RenderDetail();
    }

    private void RenderDetail()
    {
        var entry = _snapshot.Find(_selectedKey);
        if (entry is null)
        {
            _detailHost.Content = BuildEmptyDetail();
            return;
        }

        if (entry.Ticket is { } ticket)
        {
            _detailHost.Content = new TicketDetailView(ticket, entry.LinkedEmails, entry.Links, _t, _openUrl);
            return;
        }

        if (entry.Email is { } email)
        {
            _detailHost.Content = new EmailDetailView(email, _t, _openUrl);
            return;
        }

        _detailHost.Content = BuildEmptyDetail();
    }

    private Control BuildEmptyDetail()
    {
        var stack = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 360,
        };
        var icon = WorkspaceUi.Icon(LucideIconKind.MousePointerClick, 30, ArcDesignTokenKind.TextMuted);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(icon);
        var title = WorkspaceUi.Text(_t("WorkspacePickTitle"), ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeBase, semibold: true, wrap: true);
        title.TextAlignment = TextAlignment.Center;
        title.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(title);
        var desc = WorkspaceUi.Text(_t("WorkspacePickDesc"), ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeSM, wrap: true);
        desc.TextAlignment = TextAlignment.Center;
        desc.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(desc);
        return stack;
    }

    private static TKCode.Arc.Button BuildGhostIconButton(LucideIconKind kind, string tooltip)
    {
        var button = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 24,
            Height = 24,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            Content = WorkspaceUi.Icon(kind, 13, ArcDesignTokenKind.TextSecondary),
        };
        ToolTip.SetTip(button, tooltip);
        return button;
    }

    private void CloseSelf()
    {
        if (TopLevel.GetTopLevel(this) is Window window) window.Close();
    }
}
