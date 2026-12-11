using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Components;

namespace Automation.Views;

/// <summary>自动化中心里的一行定时程序。</summary>
public sealed record CenterRow(string Id, string Name, string Time, string Status, bool Running);

/// <summary>自动化中心里的一行脚本。</summary>
public sealed record ScriptRowView(string File, string Schedule, string Binding, bool Running);

/// <summary>
/// 自动化中心 —— 右键菜单唯一入口。
/// 定时程序和脚本都以行内列表展示，操作直接在行上完成。
/// </summary>
public sealed class AutomationCenterView : UserControl
{
    private readonly Func<IReadOnlyList<CenterRow>> _loadPrograms;
    private readonly Func<CenterRow, Task> _run;
    private readonly Func<CenterRow, Task> _stop;
    private readonly Func<CenterRow, Task> _edit;
    private readonly Func<Task> _add;

    private readonly Func<IReadOnlyList<ScriptRowView>> _loadScripts;
    private readonly Func<ScriptRowView, Task> _runScript;
    private readonly Func<ScriptRowView, Task> _scheduleScript;
    private readonly Func<ScriptRowView, Task> _deleteScript;
    private readonly Func<ScriptRowView, bool?, Task> _bindScript;

    private readonly Func<string, string> _t;

    private readonly StackPanel _programRows;
    private readonly StackPanel _scriptRows;
    private Avalonia.Controls.Primitives.Popup? _openPopup;

    public AutomationCenterView(
        Func<IReadOnlyList<CenterRow>> loadPrograms,
        Func<CenterRow, Task> run,
        Func<CenterRow, Task> stop,
        Func<CenterRow, Task> edit,
        Func<Task> add,
        Func<IReadOnlyList<ScriptRowView>> loadScripts,
        Func<ScriptRowView, Task> runScript,
        Func<ScriptRowView, Task> scheduleScript,
        Func<ScriptRowView, Task> deleteScript,
        Func<ScriptRowView, bool?, Task> bindScript,
        Func<Action, IDisposable> subscribe,
        Func<string, string> localize)
    {
        _loadPrograms = loadPrograms;
        _run = run;
        _stop = stop;
        _edit = edit;
        _add = add;
        _loadScripts = loadScripts;
        _runScript = runScript;
        _scheduleScript = scheduleScript;
        _deleteScript = deleteScript;
        _bindScript = bindScript;
        _t = localize;

        // 脚本库在别处变化（拖入挂载、运行结束）时自动刷新列表
        var subscription = subscribe(() => Avalonia.Threading.Dispatcher.UIThread.Post(ReloadScripts));
        DetachedFromVisualTree += (_, _) => subscription.Dispose();

        Width = 360;

        _programRows = new StackPanel { Spacing = 6 };
        _scriptRows = new StackPanel { Spacing = 6 };

        var programHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var programTitle = SectionTitle(_t("CenterPrograms"));
        var addButton = ArcActions.Ghost(_t("CenterAdd"), LucideIconKind.Plus);
        addButton.Click += async (_, _) => { await _add(); ReloadPrograms(); };
        Grid.SetColumn(programTitle, 0);
        Grid.SetColumn(addButton, 1);
        programHeader.Children.Add(programTitle);
        programHeader.Children.Add(addButton);

        var scriptHeader = SectionTitle(_t("CenterScripts"));
        var scriptHint = Muted(_t("CenterScriptsHint"), 10);

        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                programHeader,
                _programRows,
                scriptHeader,
                _scriptRows,
                scriptHint,
            },
        };

        var card = new ArcDialogCard
        {
            Title = _t("CenterTitle"),
            Icon = LucideIconKind.Bot,
            Compact = true,
            Width = 360,
            Body = new ScrollViewer
            {
                Content = body,
                MaxHeight = 380,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };

        Content = card;
        ReloadPrograms();
        ReloadScripts();
    }

    private void ReloadPrograms()
    {
        _programRows.Children.Clear();

        var items = _loadPrograms();
        if (items.Count == 0)
        {
            _programRows.Children.Add(Muted(_t("CenterEmpty"), 11));
            _programRows.Children.Add(Muted(_t("CenterEmptyHint"), 10));
            return;
        }

        foreach (var row in items)
            _programRows.Children.Add(BuildProgramRow(row));
    }

    private void ReloadScripts()
    {
        _openPopup?.IsOpen = false;
        _openPopup = null;
        _scriptRows.Children.Clear();

        var items = _loadScripts();
        if (items.Count == 0)
        {
            _scriptRows.Children.Add(Muted(_t("CenterScriptsEmpty"), 11));
            return;
        }

        foreach (var row in items)
            _scriptRows.Children.Add(BuildScriptRow(row));
    }

    private Control BuildProgramRow(CenterRow row)
    {
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (row.Running)
        {
            var stop = IconButton(LucideIconKind.Square, _t("CenterStop"));
            stop.Click += async (_, _) => { await _stop(row); ReloadPrograms(); };
            buttons.Children.Add(stop);
        }
        else
        {
            var run = IconButton(LucideIconKind.Play, _t("CenterRun"));
            run.Click += async (_, _) => { await _run(row); ReloadPrograms(); };
            buttons.Children.Add(run);
        }

        var edit = IconButton(LucideIconKind.Pencil, _t("CenterEdit"));
        edit.Click += async (_, _) => { await _edit(row); ReloadPrograms(); };
        buttons.Children.Add(edit);

        return Row(row.Name, $"{row.Time} · {row.Status}", buttons);
    }

    private Control BuildScriptRow(ScriptRowView row)
    {
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var run = IconButton(LucideIconKind.Play, _t("CenterRun"));
        run.IsEnabled = !row.Running;
        run.Click += async (_, _) => { await _runScript(row); ReloadScripts(); };
        buttons.Children.Add(run);

        var schedule = IconButton(LucideIconKind.Clock, _t("CenterSchedule"));
        schedule.Click += async (_, _) => { await _scheduleScript(row); ReloadScripts(); };
        buttons.Children.Add(schedule);

        // 浮动菜单：用真实 Popup 窗口承载 Arc MenuSurface，避免 overlay 浮层阴影被裁切
        var bind = IconButton(LucideIconKind.MousePointerClick, _t("CenterBind"));

        Avalonia.Controls.Primitives.Popup? bindPopup = null;

        var bindSurface = new TKCode.Arc.MenuSurface
        {
            Variant = MenuSurfaceVariant.Dropdown,
        };

        void AddBindEntry(string header, LucideIconKind icon, bool? single)
        {
            var entry = new TKCode.Arc.MenuEntry
            {
                Header = header,
                Icon = YopetIcons.Create(icon, 16),
            };
            entry.Click += async (_, _) =>
            {
                if (bindPopup is not null) bindPopup.IsOpen = false;
                await _bindScript(row, single);
                ReloadScripts();
            };
            bindSurface.Items.Add(entry);
        }

        AddBindEntry(_t("ScBindSingleOption"), LucideIconKind.MousePointerClick, true);
        AddBindEntry(_t("ScBindDoubleOption"), LucideIconKind.MousePointerClick, false);
        AddBindEntry(_t("ScBindNone"), LucideIconKind.X, null);

        bindPopup = new Avalonia.Controls.Primitives.Popup
        {
            PlacementTarget = bind,
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            HorizontalOffset = -6,
            VerticalOffset = 4,
            IsLightDismissEnabled = true,
            Child = new Border
            {
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                Child = bindSurface,
            },
        };

        bind.Click += (_, _) =>
        {
            if (bindPopup is null) return;
            if (_openPopup is { } open && !ReferenceEquals(open, bindPopup)) open.IsOpen = false;
            bindPopup.IsOpen = !bindPopup.IsOpen;
            _openPopup = bindPopup.IsOpen ? bindPopup : null;
        };
        buttons.Children.Add(bind);

        var delete = IconButton(LucideIconKind.Trash2, _t("CenterDelete"));
        delete.Click += async (_, _) => { await _deleteScript(row); ReloadScripts(); };
        buttons.Children.Add(delete);

        var subtitle = string.Join(" · ", new[]
        {
            row.Schedule,
            row.Binding,
            row.Running ? _t("ScRunning") : "",
        }.Where(part => !string.IsNullOrEmpty(part)));

        // Popup 必须挂在可视树中才会打开，所以和行一起放进一个容器
        var holder = new StackPanel { Spacing = 0 };
        holder.Children.Add(Row(row.File, subtitle, buttons));
        holder.Children.Add(bindPopup);
        return holder;
    }

    private static Control Row(string title, string subtitle, Control actions)
    {
        var surface = new ArcSurface
        {
            Padding = new Thickness(9, 7, 8, 7),
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") },
        };

        var grid = (Grid)surface.Child!;

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(name, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        text.Children.Add(name);
        text.Children.Add(Muted(subtitle, 9));

        Grid.SetColumn(text, 0);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(text);
        grid.Children.Add(actions);
        return surface;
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
            Width = 28,
            Height = 24,
            Padding = new Thickness(0),
        };
        ToolTip.SetTip(button, tooltip);
        return button;
    }

    private static TextBlock SectionTitle(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(block, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        return block;
    }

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
}
