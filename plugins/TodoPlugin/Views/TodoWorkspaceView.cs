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
    private readonly Func<IReadOnlyList<string>, Task> _compose;

    private readonly StackPanel _headerActions;
    private readonly TKCode.Arc.Button _syncButton;
    private readonly TKCode.Arc.Button _collapseButton;
    private readonly TextBlock _syncInfo;
    private readonly TKCode.Arc.SearchField _search;
    private readonly TKCode.Arc.SegmentedControl _segments;
    private readonly TKCode.Arc.Select _typeSelect;
    private readonly TKCode.Arc.Select _stateSelect;
    private readonly Border _selectionBar;
    private readonly TextBlock _selectionText;
    private readonly StackPanel _listPanel;
    private readonly ContentControl _detailHost;
    private readonly Border _detailFrame;
    private readonly Grid _root;

    private readonly HashSet<string> _checkedKeys = new(StringComparer.Ordinal);

    private WorkspaceSnapshot _snapshot = WorkspaceSnapshot.Empty;
    private string _filter = "all";
    private string _typeFilter = WorkspaceDefaults.FilterDefault;
    private string _stateFilter = WorkspaceDefaults.FilterDefault;
    private string _query = "";
    private string? _selectedKey;
    private bool _detailOpen;
    private bool _syncing;
    private bool _updatingFilterSelects;

    public TodoWorkspaceView(
        Func<WorkspaceSnapshot> load,
        Func<string, string> localize,
        Func<Task> sync,
        Func<string, Task> openUrl,
        Func<Task> collapse,
        Func<IReadOnlyList<string>, Task>? compose = null)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _t = localize ?? throw new ArgumentNullException(nameof(localize));
        _sync = sync ?? throw new ArgumentNullException(nameof(sync));
        _openUrl = openUrl ?? throw new ArgumentNullException(nameof(openUrl));
        _collapse = collapse ?? throw new ArgumentNullException(nameof(collapse));
        _compose = compose ?? (_ => Task.CompletedTask);

        // ── 右侧详情容器 ──
        _detailHost = new ContentControl
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _detailFrame = new Border
        {
            Padding = new Thickness(16),
            BorderThickness = new Thickness(1),
            Child = _detailHost,
            IsVisible = false,
        };
        ArcTokens.Bind(_detailFrame, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(_detailFrame, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        _detailFrame.BindCornerRadius(ArcDesignTokenKind.RadiusPanel);

        // ── 左侧：同步信息 / 搜索 / 筛选 / 列表 ──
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
            RenderSegments();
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

        // 类型 / 状态筛选：默认只优先显示常见类型与待处理状态，也可切到全部或单个状态（如 Retest / Fixed）
        _typeSelect = new TKCode.Arc.Select
        {
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxDropDownHeight = 260,
        };
        ToolTip.SetTip(_typeSelect, _t("FilterTypeDefaultTip"));
        _typeSelect.SelectionChanged += (_, _) =>
        {
            if (_updatingFilterSelects) return;
            _typeFilter = (_typeSelect.SelectedValue?.ToString() ?? WorkspaceDefaults.FilterDefault).Trim();
            if (_typeFilter.Length == 0) _typeFilter = WorkspaceDefaults.FilterDefault;
            RenderSegments();
            RenderList();
        };

        _stateSelect = new TKCode.Arc.Select
        {
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxDropDownHeight = 260,
        };
        ToolTip.SetTip(_stateSelect, _t("FilterStateDefaultTip"));
        _stateSelect.SelectionChanged += (_, _) =>
        {
            if (_updatingFilterSelects) return;
            _stateFilter = (_stateSelect.SelectedValue?.ToString() ?? WorkspaceDefaults.FilterDefault).Trim();
            if (_stateFilter.Length == 0) _stateFilter = WorkspaceDefaults.FilterDefault;
            RenderSegments();
            RenderList();
        };

        var filterRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 6,
        };
        Grid.SetColumn(_typeSelect, 0);
        Grid.SetColumn(_stateSelect, 1);
        filterRow.Children.Add(_typeSelect);
        filterRow.Children.Add(_stateSelect);

        _listPanel = new StackPanel { Spacing = 6 };

        var listScroll = new ScrollArea
        {
            Content = _listPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 2, 0, 0),
            Padding = new Thickness(0, 0, 4, 0),
        };

        // ── 底部勾选操作条：勾选已处理条目 → 写汇报邮件 ──
        _selectionText = WorkspaceUi.Text("", ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS, semibold: true);

        var clearSelection = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 24,
            MinHeight = 0,
            Padding = new Thickness(6, 0, 6, 0),
            Content = WorkspaceUi.Text(_t("ClearSelection"), ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS),
        };
        clearSelection.Click += (_, _) =>
        {
            _checkedKeys.Clear();
            UpdateSelectionBar();
            RenderList();
        };

        var composeButton = YopetActions.Primary(_t("ComposeReport"), LucideIconKind.Send);
        composeButton.Height = 26;
        composeButton.MinHeight = 0;
        composeButton.Padding = new Thickness(10, 0, 10, 0);
        composeButton.Click += async (_, _) =>
        {
            if (_checkedKeys.Count == 0) return;
            await _compose(_checkedKeys.ToList());
        };

        var selectionGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4 };
        Grid.SetColumn(_selectionText, 0);
        Grid.SetColumn(clearSelection, 1);
        Grid.SetColumn(composeButton, 2);
        selectionGrid.Children.Add(_selectionText);
        selectionGrid.Children.Add(clearSelection);
        selectionGrid.Children.Add(composeButton);

        _selectionBar = new Border
        {
            Padding = new Thickness(9, 6, 8, 6),
            BorderThickness = new Thickness(1),
            IsVisible = false,
            Child = selectionGrid,
        };
        ArcTokens.Bind(_selectionBar, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(_selectionBar, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        _selectionBar.BindCornerRadius(ArcDesignTokenKind.RadiusControl);

        var left = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto"),
            RowSpacing = 8,
        };
        Grid.SetRow(_syncInfo, 0);
        Grid.SetRow(_search, 1);
        Grid.SetRow(_segments, 2);
        Grid.SetRow(filterRow, 3);
        Grid.SetRow(listScroll, 4);
        Grid.SetRow(_selectionBar, 5);
        left.Children.Add(_syncInfo);
        left.Children.Add(_search);
        left.Children.Add(_segments);
        left.Children.Add(filterRow);
        left.Children.Add(listScroll);
        left.Children.Add(_selectionBar);

        // 默认只看票据列表（明细收起）；点击条目后才展开右侧明细
        _root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,0"),
            ColumnSpacing = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(_detailFrame, 1);
        _root.Children.Add(left);
        _root.Children.Add(_detailFrame);

        Content = _root;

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

    public bool IsDetailOpen => _detailOpen;

    /// <summary>同步进度提示（例如「正在抓取邮件并调用 AI 分析…」）；传 null 恢复显示上次同步时间。</summary>
    public void ShowSyncProgress(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            RenderSyncInfo();
            return;
        }

        _syncInfo.Text = message;
        ToolTip.SetTip(_syncInfo, null);
    }

    public void Reload()
    {
        _snapshot = _load();
        var alive = _snapshot.Entries.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
        _checkedKeys.RemoveWhere(key => !alive.Contains(key));

        if (_detailOpen && (_selectedKey is null || _snapshot.Find(_selectedKey) is null))
        {
            _detailOpen = false;
            _selectedKey = null;
        }
        if (!_detailOpen) _selectedKey = null;

        RenderFilterSelects();
        RenderSegments();
        RenderSyncInfo();
        UpdateSelectionBar();
        ApplyDetailLayout();
        RenderList();
        RenderDetail();
    }

    private void ApplyDetailLayout()
    {
        _detailFrame.IsVisible = _detailOpen;
        _root.ColumnDefinitions = _detailOpen
            ? new ColumnDefinitions("392,*")
            : new ColumnDefinitions("*,0");
        _root.ColumnSpacing = _detailOpen ? 14 : 0;
    }

    /// <summary>点击条目：展开右侧明细并显示该条目。</summary>
    public void OpenDetail(string key)
    {
        if (_snapshot.Find(key) is null) return;
        if (_detailOpen && string.Equals(_selectedKey, key, StringComparison.Ordinal)) return;

        _selectedKey = key;
        _detailOpen = true;
        ApplyDetailLayout();
        RenderList();
        RenderDetail();
    }

    /// <summary>收起右侧明细，回到全宽的票据列表视图。</summary>
    public void CollapseDetail()
    {
        if (!_detailOpen) return;

        _detailOpen = false;
        _selectedKey = null;
        ApplyDetailLayout();
        _detailHost.Content = null;
        RenderList();
    }

    private void RenderFilterSelects()
    {
        _updatingFilterSelects = true;
        try
        {
            var tickets = _snapshot.Entries
                .Where(entry => entry.Ticket is not null)
                .Select(entry => entry.Ticket!)
                .ToList();

            var typeOptions = new List<SelectOption>
            {
                new(WorkspaceDefaults.FilterDefault, _t("FilterTypeDefault")),
                new(WorkspaceDefaults.FilterAll, _t("FilterTypeAll")),
            };
            foreach (var type in WorkspaceDefaults.BuildTypeOptions(tickets))
                typeOptions.Add(new SelectOption(type, type));

            _typeSelect.ItemsSource = typeOptions;
            var typeIndex = typeOptions.FindIndex(option =>
                string.Equals(option.Value?.ToString(), _typeFilter, StringComparison.OrdinalIgnoreCase));
            if (typeIndex < 0)
            {
                _typeFilter = WorkspaceDefaults.FilterDefault;
                typeIndex = 0;
            }
            _typeSelect.SelectedIndex = typeIndex;

            var stateOptions = new List<SelectOption>
            {
                new(WorkspaceDefaults.FilterDefault, _t("FilterStateDefault")),
                new(WorkspaceDefaults.FilterAll, _t("FilterStateAll")),
            };
            foreach (var state in WorkspaceDefaults.BuildStateOptions(tickets))
                stateOptions.Add(new SelectOption(state, state));

            _stateSelect.ItemsSource = stateOptions;
            var stateIndex = stateOptions.FindIndex(option =>
                string.Equals(option.Value?.ToString(), _stateFilter, StringComparison.OrdinalIgnoreCase));
            if (stateIndex < 0)
            {
                _stateFilter = WorkspaceDefaults.FilterDefault;
                stateIndex = 0;
            }
            _stateSelect.SelectedIndex = stateIndex;
        }
        finally
        {
            _updatingFilterSelects = false;
        }
    }

    private bool MatchesTicketFilters(WorkspaceEntry entry) =>
        entry.Ticket is not { } ticket
        || WorkspaceDefaults.MatchesTicket(ticket, _typeFilter, _stateFilter);

    private IEnumerable<WorkspaceEntry> FilteredPool() =>
        _snapshot.Entries
            .Where(MatchesTicketFilters)
            .Where(entry => _query.Length == 0 || Matches(entry, _query));

    private void OnEntryCheckedChanged(string key, bool isChecked)
    {
        if (isChecked) _checkedKeys.Add(key);
        else _checkedKeys.Remove(key);
        UpdateSelectionBar();
    }

    private void UpdateSelectionBar()
    {
        _selectionBar.IsVisible = _checkedKeys.Count > 0;
        _selectionText.Text = string.Format(_t("SelectedCountFmt"), _checkedKeys.Count);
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
        var pool = FilteredPool().ToList();
        _segments.ItemsSource = new[]
        {
            new SegmentedOption("all", string.Format(_t("WorkspaceSegmentAllFmt"), pool.Count)),
            new SegmentedOption("tickets", string.Format(_t("WorkspaceSegmentTicketsFmt"), pool.Count(entry => entry.IsTicket))),
            new SegmentedOption("emails", string.Format(_t("WorkspaceSegmentEmailsFmt"), pool.Count(entry => !entry.IsTicket))),
            new SegmentedOption("mine", string.Format(_t("WorkspaceSegmentMineFmt"), pool.Count(entry => entry.IsTicket && entry.IsMine))),
        };
        _segments.SelectedIndex = index < 0 ? 0 : Math.Min(index, 3);
    }

    private IReadOnlyList<WorkspaceEntry> VisibleEntries()
    {
        IEnumerable<WorkspaceEntry> items = FilteredPool();

        items = _filter switch
        {
            "tickets" => items.Where(entry => entry.IsTicket),
            "emails" => items.Where(entry => !entry.IsTicket),
            "mine" => items.Where(entry => entry.IsTicket && entry.IsMine),
            _ => items,
        };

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
                onSelect: SelectEntry,
                isChecked: _checkedKeys.Contains(entry.Key),
                onCheckedChanged: OnEntryCheckedChanged,
                inlineTitle: !_detailOpen));
        }
    }

    private void SelectEntry(string key) => OpenDetail(key);

    private void RenderDetail()
    {
        if (!_detailOpen || _selectedKey is null)
        {
            _detailHost.Content = null;
            return;
        }

        var entry = _snapshot.Find(_selectedKey);
        if (entry is null)
        {
            _detailHost.Content = null;
            return;
        }

        if (entry.Ticket is { } ticket)
        {
            _detailHost.Content = new TicketDetailView(ticket, entry.LinkedEmails, entry.Links, _t, _openUrl, CollapseDetail);
            return;
        }

        if (entry.Email is { } email)
        {
            _detailHost.Content = new EmailDetailView(email, _t, _openUrl, CollapseDetail);
            return;
        }

        _detailHost.Content = null;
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
