using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using TodoPlugin.Core;
using yopet.UI.Animation;
using yopet.UI.Components;

namespace TodoPlugin.Views;

public enum TodoDateHealth
{
    Green,
    Yellow,
    Red,
}

/// <summary>看板一行：标题、状态/优先级/截止信息、是否已完成、收件日期、优先级。</summary>
public sealed record TodoRowData(
    string Id,
    string Title,
    string Meta,
    bool Done,
    string DueKey,
    string ReceivedDate,
    string CreatedDate,
    string Priority);

/// <summary>
/// 待办看板 —— 尺寸/字体/行布局对齐 Agent Hooks；
/// 状态筛选项直接放在页面里；日期筛选用 DatePicker，口径是记录加入应用的日期；
/// 行本身不响应点击，完成/编辑/更多都是右侧独立图标按钮。
/// </summary>
public sealed class TodoBoardView : UserControl
{
    private readonly Func<IReadOnlyList<TodoRowData>> _load;
    private readonly Func<string, string> _t;

    private readonly Func<Task> _add;
    private readonly Func<Task> _import;
    private readonly Func<Task> _refresh;
    private readonly Func<Task> _export;
    private readonly Func<Task> _openSettings;
    private readonly Func<string, Task> _toggle;
    private readonly Func<string, Task> _edit;
    private readonly Func<string, Task> _openSource;
    private readonly Func<string, Task> _delete;
    private readonly Func<Task> _expand;

    private readonly Grid _filterBar;
    private readonly StackPanel _rows;
    private readonly YopetDialogCard _card;

    private string _statusFilter = "active";
    private string? _selectedDate = DateTime.Today.ToString("yyyy-MM-dd"); // 默认今天
    private IReadOnlyList<TodoRowData> _all = Array.Empty<TodoRowData>();

    public TodoBoardView(
        Func<IReadOnlyList<TodoRowData>> load,
        Func<string, string> localize,
        Func<Task> add,
        Func<Task> import,
        Func<Task> refresh,
        Func<Task> export,
        Func<Task> openSettings,
        Func<string, Task> toggle,
        Func<string, Task> edit,
        Func<string, Task> openSource,
        Func<string, Task> delete,
        Func<Task>? expand = null)
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _t = localize ?? throw new ArgumentNullException(nameof(localize));
        _add = add;
        _import = import;
        _refresh = refresh;
        _export = export;
        _openSettings = openSettings;
        _toggle = toggle;
        _edit = edit;
        _openSource = openSource;
        _delete = delete;
        _expand = expand ?? (() => Task.CompletedTask);

        Width = 300;

        _filterBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 2,
            Height = 32,
            Margin = new Thickness(0, 0, 0, 6),
        };
        _rows = new StackPanel { Spacing = 8 };

        var scroll = new ScrollViewer
        {
            Content = _rows,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var body = new Grid
        {
            Height = yopet.UI.Theme.YopetLayout.DialogBodyHeight,
            RowDefinitions = new RowDefinitions("Auto,*"),
        };
        Grid.SetRow(_filterBar, 0);
        Grid.SetRow(scroll, 1);
        body.Children.Add(_filterBar);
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

    public bool IsOpen => TopLevel.GetTopLevel(this) is not null;

    public void Reload()
    {
        _all = _load();

        var dateItems = _all.Where(MatchesDate).ToList();
        BuildFilterBar(dateItems);

        var items = dateItems.Where(MatchesStatus).ToList();

        _rows.Children.Clear();
        if (items.Count == 0)
        {
            _rows.Children.Add(BuildEmpty(dateItems.Count, _all.Count));
            return;
        }

        foreach (var item in items)
            _rows.Children.Add(BuildRow(item));

        MotionKit.Reveal(_rows, 6, 0);
    }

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
            CloseHost();
            await _add();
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
            LucideIconKind.Rows3,
            _t("More"),
            new (string Header, LucideIconKind Icon, Func<Task> Action)[]
            {
                (_t("Refresh"), LucideIconKind.RefreshCw, () => RefreshAsync()),
                (_t("BoardExport"), LucideIconKind.FileText, _export),
                (_t("BoardSettings"), LucideIconKind.Settings, _openSettings),
            }));

        // 右上角放大：进入票据 + 邮件的工作区大页面
        var expand = IconButton(LucideIconKind.Maximize2, _t("ExpandWorkspace"));
        expand.Click += async (_, _) =>
        {
            CloseHost();
            await _expand();
        };
        panel.Children.Add(expand);

        return panel;
    }

    private void BuildFilterBar(IReadOnlyList<TodoRowData> dateItems)
    {
        _filterBar.Children.Clear();

        var activeCount = dateItems.Count(item => !item.Done);
        var allCount = dateItems.Count;
        var doneCount = dateItems.Count(item => item.Done);

        var chips = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        chips.Children.Add(StatusChip("active", $"{_t("FilterActive")} {activeCount}"));
        chips.Children.Add(StatusChip("all", $"{_t("FilterAll")} {allCount}"));
        chips.Children.Add(StatusChip("done", $"{_t("FilterDone")} {doneCount}"));
        Grid.SetColumn(chips, 0);
        _filterBar.Children.Add(chips);

        var dateArea = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var dateText = new TextBlock
        {
            Text = _selectedDate is null ? _t("AllDates") : FormatDate(_selectedDate),
            FontSize = 9,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var health = HealthFor(_selectedDate);
        if (health is { } value)
            dateText.Foreground = HealthBrush(value);
        else
            ArcTokens.Bind(dateText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var dateButton = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 24,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(4, 0, 4, 0),
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Right,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new LucideIcon
                    {
                        Kind = LucideIconKind.CalendarClock,
                        Size = 11,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    dateText,
                },
            },
        };
        ToolTip.SetTip(dateButton, _t("DateFilter"));

        dateButton.Click += (_, _) => ShowCalendarWindow();
        dateArea.Children.Add(dateButton);

        if (_selectedDate is not null)
        {
            var clear = IconButton(LucideIconKind.X, _t("AllDates"));
            clear.Width = 18;
            clear.Height = 18;
            clear.Click += (_, _) =>
            {
                _selectedDate = null;
                Reload();
            };
            dateArea.Children.Add(clear);
        }

        Grid.SetColumn(dateArea, 1);
        _filterBar.Children.Add(dateArea);
    }

    private void ShowCalendarWindow()
    {
        var initial = _selectedDate is null
            ? DateTime.Today
            : ParseDate(_selectedDate).ToDateTime(TimeOnly.MinValue);

        Window? window = null;
        var body = BuildCalendarBody(
            initial,
            date =>
            {
                _selectedDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                window?.Close();
                Reload();
            },
            () => window?.Close());

        var surface = new Border
        {
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            Child = body,
        };
        ArcTokens.Bind(surface, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(surface, Border.BorderBrushProperty, ArcDesignTokenKind.Border);

        var owner = TopLevel.GetTopLevel(this) as Window;
        window = new Window
        {
            Width = 300,
            Height = 300,
            SizeToContent = SizeToContent.Manual,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            WindowDecorations = WindowDecorations.None,
            CanResize = false,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Brushes.Transparent,
            Content = surface,
        };

        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) window.Close();
        };
        window.Deactivated += (_, _) => window.Close();

        if (owner is not null) window.Show(owner);
        else window.Show();
    }

    private Control BuildCalendarBody(
        DateTime initial,
        Action<DateTime> pick,
        Action close)
    {
        var display = new DateTime(initial.Year, initial.Month, 1);
        var monthLabel = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ArcTokens.Bind(monthLabel, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var days = new Grid
        {
            RowDefinitions = new RowDefinitions("30,30,30,30,30,30"),
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*"),
        };

        void Render()
        {
            monthLabel.Text = display.ToString("Y", CultureInfo.CurrentUICulture);
            days.Children.Clear();

            var first = display;
            var offset = (int)first.DayOfWeek;
            var count = DateTime.DaysInMonth(display.Year, display.Month);

            for (var i = 0; i < 42; i++)
            {
                var day = i - offset + 1;
                if (day < 1 || day > count) continue;

                var date = new DateTime(display.Year, display.Month, day);
                var key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var cell = BuildDayCell(
                    day,
                    HealthFor(key),
                    string.Equals(_selectedDate, key, StringComparison.Ordinal),
                    date == DateTime.Today);
                cell.PointerPressed += (_, e) =>
                {
                    pick(date);
                    e.Handled = true;
                };
                Grid.SetRow(cell, i / 7);
                Grid.SetColumn(cell, i % 7);
                days.Children.Add(cell);
            }
        }

        var prev = IconButton(LucideIconKind.ChevronLeft, _t("PreviousMonth"));
        prev.Click += (_, _) =>
        {
            display = display.AddMonths(-1);
            Render();
        };

        var next = IconButton(LucideIconKind.ChevronRight, _t("NextMonth"));
        next.Click += (_, _) =>
        {
            display = display.AddMonths(1);
            Render();
        };

        var today = YopetActions.Ghost(_t("TodayButton"));
        today.Click += (_, _) => pick(DateTime.Today);

        var closeButton = IconButton(LucideIconKind.X, _t("Cancel"));
        closeButton.Click += (_, _) => close();

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"),
            ColumnSpacing = 2,
        };
        Grid.SetColumn(prev, 0);
        Grid.SetColumn(monthLabel, 1);
        Grid.SetColumn(next, 2);
        Grid.SetColumn(today, 3);
        Grid.SetColumn(closeButton, 4);
        header.Children.Add(prev);
        header.Children.Add(monthLabel);
        header.Children.Add(next);
        header.Children.Add(today);
        header.Children.Add(closeButton);

        var weekdays = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*"),
            Height = 18,
        };
        var names = CultureInfo.CurrentUICulture.DateTimeFormat.AbbreviatedDayNames;
        for (var i = 0; i < 7; i++)
        {
            var label = new TextBlock
            {
                Text = names[i],
                FontSize = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(label, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
            Grid.SetColumn(label, i);
            weekdays.Children.Add(label);
        }

        var legend = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        };
        legend.Children.Add(LegendDot("#22C55E", _t("CalendarLegendDone")));
        legend.Children.Add(LegendDot("#EAB308", _t("CalendarLegendPartial")));
        legend.Children.Add(LegendDot("#EF4444", _t("CalendarLegendHigh")));

        Render();

        return new StackPanel
        {
            Spacing = 2,
            Children = { header, weekdays, days, legend },
        };
    }

    private Control BuildDayCell(int day, TodoDateHealth? health, bool selected, bool today)
    {
        var text = new TextBlock
        {
            Text = day.ToString(CultureInfo.InvariantCulture),
            FontSize = 10,
            FontWeight = selected || today ? FontWeight.SemiBold : FontWeight.Normal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var cell = new Border
        {
            Height = 28,
            Margin = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(selected ? 1 : 0),
            Background = health is { } value
                ? new SolidColorBrush(WithAlpha(HealthColor(value), 40))
                : Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = text,
        };

        if (selected)
            ArcTokens.Bind(cell, Border.BorderBrushProperty, ArcDesignTokenKind.Accent);

        if (health is { } healthValue)
            text.Foreground = HealthBrush(healthValue);
        else
            ArcTokens.Bind(text, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        return cell;
    }

    private Control LegendDot(string color, string label)
    {
        var dot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.Parse(color)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var text = new TextBlock
        {
            Text = label,
            FontSize = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(text, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            Children = { dot, text },
        };
    }

    private static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    private Control StatusChip(string key, string label)
    {
        var selected = _statusFilter == key;
        var text = new TextBlock
        {
            Text = label,
            FontSize = 8.5,
            FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(
            text,
            TextBlock.ForegroundProperty,
            selected ? ArcDesignTokenKind.Foreground : ArcDesignTokenKind.TextMuted);

        var button = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = text,
            Height = 24,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(2, 0, 2, 0),
            CornerRadius = new CornerRadius(12),
        };
        button.Click += (_, _) =>
        {
            _statusFilter = key;
            Reload();
        };
        return button;
    }

    private async Task RefreshAsync()
    {
        await _refresh();
        Reload();
    }

    private bool MatchesStatus(TodoRowData item) => _statusFilter switch
    {
        "all" => true,
        "done" => item.Done,
        _ => !item.Done,
    };

    private bool MatchesDate(TodoRowData item) =>
        _selectedDate is null || item.CreatedDate == _selectedDate;

    private TodoDateHealth? HealthFor(string? date)
    {
        if (date is null) return null;

        var items = _all.Where(item => item.CreatedDate == date).ToList();
        if (items.Count == 0) return null;

        if (items.Any(item =>
                !item.Done
                && string.Equals(item.Priority, TodoPriority.High, StringComparison.OrdinalIgnoreCase)))
            return TodoDateHealth.Red;

        return items.All(item => item.Done)
            ? TodoDateHealth.Green
            : TodoDateHealth.Yellow;
    }

    private static DateOnly ParseDate(string key) =>
        DateOnly.ParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string FormatDate(string key) =>
        DateOnly.TryParse(key, out var date) ? date.ToString("MM-dd") : key;

    private static IBrush HealthBrush(TodoDateHealth health) =>
        new SolidColorBrush(HealthColor(health));

    private static Color HealthColor(TodoDateHealth health) => Color.Parse(health switch
    {
        TodoDateHealth.Green => "#22C55E",
        TodoDateHealth.Yellow => "#EAB308",
        _ => "#EF4444",
    });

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
            data.Done ? ArcDesignTokenKind.Success : ArcDesignTokenKind.TextMuted);

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = data.Title,
            FontSize = 12,
            FontWeight = data.Done ? FontWeight.Normal : FontWeight.SemiBold,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(
            title,
            TextBlock.ForegroundProperty,
            data.Done ? ArcDesignTokenKind.TextMuted : ArcDesignTokenKind.Foreground);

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
            data.Done ? LucideIconKind.CircleCheck : LucideIconKind.Check,
            data.Done ? _t("Reopen") : _t("Complete"));
        toggle.Click += async (_, _) =>
        {
            await _toggle(data.Id);
            Reload();
        };
        actions.Children.Add(toggle);

        var edit = IconButton(LucideIconKind.Pencil, _t("Edit"));
        edit.Click += async (_, _) =>
        {
            CloseHost();
            await _edit(data.Id);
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

    private Control BuildEmpty(int dateCount, int totalCount)
    {
        var panel = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 10, 0, 10),
        };

        var isDateEmpty = totalCount > 0 && dateCount == 0;
        var title = new TextBlock
        {
            Text = isDateEmpty ? _t("NoTodosThisDate") : _t("BoardEmptyTitle"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ArcTokens.Bind(title, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        var description = new TextBlock
        {
            Text = isDateEmpty ? _t("NoTodosThisDateDesc") : _t("BoardEmptyDesc"),
            FontSize = 9,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ArcTokens.Bind(description, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        panel.Children.Add(title);
        panel.Children.Add(description);

        if (isDateEmpty)
        {
            var all = YopetActions.Ghost(_t("ViewAllDates"));
            all.HorizontalAlignment = HorizontalAlignment.Center;
            all.Click += (_, _) =>
            {
                _selectedDate = null;
                Reload();
            };
            panel.Children.Add(all);
        }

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

    private void CloseHost()
    {
        if (TopLevel.GetTopLevel(this) is Window window) window.Close();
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
        return button;
    }
}
