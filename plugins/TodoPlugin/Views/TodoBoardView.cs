using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Animation;
using yopet.UI.Components;

namespace TodoPlugin.Views;

/// <summary>看板一行：标题、状态/优先级/截止信息、状态与日期。</summary>
public sealed record TodoRowData(
    string Id,
    string Title,
    string Meta,
    bool Closed,
    bool Completed,
    bool High,
    string DueKey);

/// <summary>
/// 待办看板 —— 尺寸/字体/行布局对齐 Agent Hooks；
/// 行本身不响应点击，完成/编辑/更多都是右侧独立图标按钮；
/// 下拉统一用 Automation 的 MenuSurface + 图标按钮；
/// 顶部日期胶囊按完成情况着色。
/// </summary>
public sealed class TodoBoardView : UserControl
{
    private readonly Func<IReadOnlyList<TodoRowData>> _load;
    private readonly Func<IReadOnlyList<TodoRowData>> _loadAll;
    private readonly Func<string> _filterLabel;
    private readonly Func<string, string> _t;

    private readonly Func<Task> _add;
    private readonly Func<Task> _import;
    private readonly Func<string, Task> _setFilter;
    private readonly Func<Task> _refresh;
    private readonly Func<Task> _export;
    private readonly Func<Task> _openSettings;
    private readonly Func<string, Task> _toggle;
    private readonly Func<string, Task> _edit;
    private readonly Func<string, Task> _openSource;
    private readonly Func<string, Task> _delete;

    private readonly StackPanel _listBody;
    private readonly WrapPanel _dateStrip;
    private readonly YopetDialogCard _card;

    private string? _selectedDate;

    public TodoBoardView(
        Func<IReadOnlyList<TodoRowData>> load,
        Func<IReadOnlyList<TodoRowData>> loadAll,
        Func<string> filterLabel,
        Func<string, string> localize,
        Func<Task> add,
        Func<Task> import,
        Func<string, Task> setFilter,
        Func<Task> refresh,
        Func<Task> export,
        Func<Task> openSettings,
        Func<string, Task> toggle,
        Func<string, Task> edit,
        Func<string, Task> openSource,
        Func<string, Task> delete)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _loadAll = loadAll ?? throw new ArgumentNullException(nameof(loadAll));
        _filterLabel = filterLabel ?? throw new ArgumentNullException(nameof(filterLabel));
        _t = localize ?? throw new ArgumentNullException(nameof(localize));
        _add = add;
        _import = import;
        _setFilter = setFilter;
        _refresh = refresh;
        _export = export;
        _openSettings = openSettings;
        _toggle = toggle;
        _edit = edit;
        _openSource = openSource;
        _delete = delete;

        Width = 300;

        _listBody = new StackPanel { Spacing = 8 };
        _dateStrip = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };

        var scroll = new ScrollViewer
        {
            Content = _listBody,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var body = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Height = yopet.UI.Theme.YopetLayout.DialogBodyHeight,
        };
        Grid.SetRow(_dateStrip, 0);
        Grid.SetRow(scroll, 1);
        body.Children.Add(_dateStrip);
        body.Children.Add(scroll);

        _card = new YopetDialogCard
        {
            Title = _t("BoardTitle"),
            Icon = LucideIconKind.List,
            Compact = true,
            Body = body,
            HeaderActions = BuildHeader(),
        };

        Content = _card;
        AttachedToVisualTree += (_, _) => Reload();
    }

    public void Reload()
    {
        var all = _loadAll();
        var groups = BuildDateGroups(all);

        if (_selectedDate is not null && groups.All(group => group.Key != _selectedDate))
            _selectedDate = null;

        RenderDateStrip(groups);

        // 选中某个日期时展示该日期的全部状态（包括已完成），
        // 否则绿色日期点进去会被「待办中」筛选藏掉。
        var items = _selectedDate is null
            ? _load()
            : _loadAll().Where(item => item.DueKey == _selectedDate).ToList();

        _card.Description = _selectedDate is null
            ? $"{_filterLabel()} · {items.Count}"
            : $"{DateLabel(_selectedDate)} · {items.Count}";

        _listBody.Children.Clear();
        if (items.Count == 0)
        {
            _listBody.Children.Add(BuildEmpty());
            return;
        }

        foreach (var item in items)
            _listBody.Children.Add(BuildRow(item));

        MotionKit.Reveal(_listBody, 6, 0);
    }

    private void RenderDateStrip(IReadOnlyList<DateGroup> groups)
    {
        _dateStrip.Children.Clear();
        _dateStrip.IsVisible = groups.Count > 0;
        if (groups.Count == 0) return;

        _dateStrip.Children.Add(BuildDateChip(
            key: null,
            label: _t("FilterAll"),
            selected: _selectedDate is null,
            tone: ArcDesignTokenKind.TextMuted,
            count: groups.Sum(group => group.Items.Count)));

        foreach (var group in groups)
        {
            _dateStrip.Children.Add(BuildDateChip(
                key: group.Key,
                label: group.Label(_t("NoDueDate")),
                selected: _selectedDate == group.Key,
                tone: group.Tone,
                count: group.Items.Count));
        }
    }

    private Control BuildDateChip(
        string? key,
        string label,
        bool selected,
        ArcDesignTokenKind tone,
        int count)
    {
        var dot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(dot, Border.BackgroundProperty, tone);

        var text = new TextBlock
        {
            Text = label,
            FontSize = 9,
            FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(
            text,
            TextBlock.ForegroundProperty,
            selected ? ArcDesignTokenKind.Foreground : ArcDesignTokenKind.TextMuted);

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Children = { dot, text },
        };

        var chip = new Border
        {
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(0, 0, 4, 4),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = content,
        };
        ArcTokens.Bind(chip, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(
            chip,
            Border.BorderBrushProperty,
            selected ? ArcDesignTokenKind.Accent : ArcDesignTokenKind.Border);

        var tooltip = string.Format(_t("DateItemCount"), count);
        ToolTip.SetTip(chip, tooltip);
        AutomationProperties.SetName(chip, $"{label} · {tooltip}");
        chip.PointerPressed += (_, e) =>
        {
            _selectedDate = key;
            Reload();
            e.Handled = true;
        };

        return chip;
    }

    private string DateLabel(string key) =>
        key.Length == 0 ? _t("NoDueDate") : (key.Length >= 10 ? key[5..] : key);

    private static IReadOnlyList<DateGroup> BuildDateGroups(IReadOnlyList<TodoRowData> items) =>
        items
            .GroupBy(item => string.IsNullOrWhiteSpace(item.DueKey) ? "" : item.DueKey)
            .Select(group => new DateGroup(group.Key, group.ToList()))
            .OrderBy(group => group.SortKey)
            .ToList();

    private Control BuildHeader()
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var add = IconButton(LucideIconKind.Plus, _t("Add"));
        add.Click += async (_, _) =>
        {
            await _add();
            Reload();
        };
        panel.Children.Add(add);

        var import = IconButton(LucideIconKind.Inbox, _t("Import"));
        import.Click += async (_, _) =>
        {
            await _import();
            Reload();
        };
        panel.Children.Add(import);

        panel.Children.Add(MenuButton(
            LucideIconKind.List,
            _t("Filter"),
            new (string Header, LucideIconKind Icon, Func<Task> Action)[]
            {
                (_t("FilterActive"), LucideIconKind.Clock, SetFilterAsync("active")),
                (_t("FilterAll"), LucideIconKind.List, SetFilterAsync("all")),
                (_t("FilterDone"), LucideIconKind.CircleCheck, SetFilterAsync("done")),
            }));

        panel.Children.Add(MenuButton(
            LucideIconKind.Rows3,
            _t("More"),
            new (string Header, LucideIconKind Icon, Func<Task> Action)[]
            {
                (_t("Refresh"), LucideIconKind.RefreshCw, RefreshAsync),
                (_t("BoardExport"), LucideIconKind.FileText, _export),
                (_t("BoardSettings"), LucideIconKind.Settings, _openSettings),
            }));

        return panel;
    }

    private Func<Task> SetFilterAsync(string filter) => async () =>
    {
        await _setFilter(filter);
        Reload();
    };

    private async Task RefreshAsync()
    {
        await _refresh();
        Reload();
    }

    private Control BuildRow(TodoRowData data)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        var dot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(
            dot,
            Border.BackgroundProperty,
            data.Closed ? ArcDesignTokenKind.Success : ArcDesignTokenKind.TextMuted);

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = data.Title,
            FontSize = 12,
            FontWeight = data.Closed ? FontWeight.Normal : FontWeight.SemiBold,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(
            title,
            TextBlock.ForegroundProperty,
            data.Closed ? ArcDesignTokenKind.TextMuted : ArcDesignTokenKind.Foreground);

        var meta = new TextBlock
        {
            Text = data.Meta,
            FontSize = 9,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(meta, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        text.Children.Add(title);
        text.Children.Add(meta);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var toggle = IconButton(
            data.Closed ? LucideIconKind.CircleCheck : LucideIconKind.Check,
            data.Closed ? _t("Reopen") : _t("Complete"));
        toggle.Click += async (_, _) =>
        {
            await _toggle(data.Id);
            Reload();
        };
        actions.Children.Add(toggle);

        var edit = IconButton(LucideIconKind.Pencil, _t("Edit"));
        edit.Click += async (_, _) =>
        {
            await _edit(data.Id);
            Reload();
        };
        actions.Children.Add(edit);

        actions.Children.Add(MenuButton(
            LucideIconKind.Rows3,
            _t("More"),
            new (string Header, LucideIconKind Icon, Func<Task> Action)[]
            {
                (_t("OpenSource"), LucideIconKind.FolderOpen, () => _openSource(data.Id)),
                (_t("Delete"), LucideIconKind.Trash2, () => _delete(data.Id)),
            }));

        Grid.SetColumn(dot, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(dot);
        grid.Children.Add(text);
        grid.Children.Add(actions);

        return new YopetSurface
        {
            Padding = new Thickness(10, 8, 10, 8),
            Child = grid,
        };
    }

    private Control BuildEmpty()
    {
        var panel = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 10, 0, 10),
        };

        var title = new TextBlock
        {
            Text = _t("BoardEmptyTitle"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ArcTokens.Bind(title, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var description = new TextBlock
        {
            Text = _t("BoardEmptyDesc"),
            FontSize = 9,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ArcTokens.Bind(description, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        panel.Children.Add(title);
        panel.Children.Add(description);
        return panel;
    }

    /// <summary>Automation 同款：图标按钮点开 MenuSurface，不用通用 DropdownMenu。</summary>
    private Control MenuButton(
        LucideIconKind kind,
        string tooltip,
        IReadOnlyList<(string Header, LucideIconKind Icon, Func<Task> Action)> entries)
    {
        var button = IconButton(kind, tooltip);
        var surface = new MenuSurface { Variant = MenuSurfaceVariant.Dropdown };

        foreach (var entry in entries)
        {
            var item = new MenuEntry
            {
                Header = entry.Header,
                Icon = new LucideIcon { Kind = entry.Icon, Size = 16 },
            };
            item.Click += async (_, _) => await entry.Action();
            surface.Items.Add(item);
        }

        button.Click += (_, _) =>
        {
            if (surface.IsOpen) surface.Close();
            else surface.Open(button, MenuOpenFocus.Surface);
        };

        return button;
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
            Width = 24,
            Height = 24,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(12),
        };
        ToolTip.SetTip(button, tooltip);
        AutomationProperties.SetName(button, tooltip);
        return button;
    }

    private sealed record DateGroup(string Key, IReadOnlyList<TodoRowData> Items)
    {
        public string Label(string noDateLabel) =>
            Key.Length == 0 ? noDateLabel : (Key.Length >= 10 ? Key[5..] : Key);

        public DateTime SortKey =>
            DateTime.TryParse(Key, out var date) ? date : DateTime.MaxValue;

        public bool HighOpen => Items.Any(item => item.High && !item.Closed);

        public bool AllDone => Items.Count > 0 && Items.All(item => item.Completed);

        public ArcDesignTokenKind Tone =>
            HighOpen ? ArcDesignTokenKind.Danger
            : AllDone ? ArcDesignTokenKind.Success
            : ArcDesignTokenKind.Warning;
    }
}
