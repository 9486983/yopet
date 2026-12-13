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
public sealed class AutomationCenterView : UserControl, IDialogPage
{
    private readonly Func<IReadOnlyList<CenterRow>> _loadPrograms;
    private readonly Func<CenterRow, Task> _run;
    private readonly Func<CenterRow, Task> _stop;
    private readonly Func<CenterRow, Task> _edit;
    private readonly Func<CenterRow, Task> _deleteProgram;
    private readonly Func<Task> _add;

    private readonly Func<IReadOnlyList<ScriptRowView>> _loadScripts;
    private readonly Func<ScriptRowView, Task> _runScript;
    private readonly Func<ScriptRowView, Task> _scheduleScript;
    private readonly Func<ScriptRowView, Task> _deleteScript;
    private readonly Func<ScriptRowView, bool?, Task> _bindScript;

    private readonly Func<string, string> _t;

    private readonly StackPanel _programRows;
    private readonly StackPanel _scriptRows;
    private readonly TKCode.Arc.Button _addButton;
    private YopetDialogCard? _shell;

    public AutomationCenterView(
        Func<IReadOnlyList<CenterRow>> loadPrograms,
        Func<CenterRow, Task> run,
        Func<CenterRow, Task> stop,
        Func<CenterRow, Task> edit,
        Func<CenterRow, Task> deleteProgram,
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
        _deleteProgram = deleteProgram;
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

        _programRows = new StackPanel { Spacing = 6 };
        _scriptRows = new StackPanel { Spacing = 6 };

        var programHeader = SectionTitle(_t("CenterPrograms"));

        // 新增程序放标题行右上角，和其他页面一样：图标按钮 + tooltip
        _addButton = IconButton(LucideIconKind.Plus, _t("CenterAdd"));
        _addButton.Click += async (_, _) => { await _add(); ReloadPrograms(); };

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

        // 外壳（圆角/标题行/宽高）由宿主 DialogPageHost 提供，这里只给内容区。
        // 列表高度跟设置中心一致，避免这一页比别的页高一截。
        Content = new ScrollViewer
        {
            Content = body,
            MaxHeight = yopet.UI.Theme.YopetLayout.DialogBodyHeight,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        ReloadPrograms();
        ReloadScripts();
    }

    // ── IDialogPage：外壳由宿主创建，页面只声明标题/图标/标题行操作 ──
    public string? Title => _t("CenterTitle");

    public LucideIconKind? Icon => LucideIconKind.Bot;

    public Control? HeaderActions => _addButton;

    public void AttachShell(YopetDialogCard card)
    {
        _shell = card;
        card.Title = Title ?? "";
    }

    private void ReloadPrograms()
    {
        // 语言切换时标题跟着变（外壳是宿主的，这里只回写标题）
        if (_shell is not null) _shell.Title = Title ?? "";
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

        var deleteButton = IconButton(LucideIconKind.Trash2, _t("CenterDelete"));
        deleteButton.Click += (_, _) => AskDelete(
            buttons,
            async () => { await _deleteProgram(row); ReloadPrograms(); },
            ReloadPrograms);
        buttons.Children.Add(deleteButton);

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

        // 官方用法：DropdownMenu.SetMenu 把任意控件变成菜单触发器（文档里的 "row more buttons"）
        var bind = IconButton(LucideIconKind.MousePointerClick, _t("CenterBind"));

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
                await _bindScript(row, single);
                ReloadScripts();
            };
            bindSurface.Items.Add(entry);
        }

        AddBindEntry(_t("ScBindSingleOption"), LucideIconKind.MousePointerClick, true);
        AddBindEntry(_t("ScBindDoubleOption"), LucideIconKind.MousePointerClick, false);
        AddBindEntry(_t("ScBindNone"), LucideIconKind.X, null);

        bind.Click += (_, _) =>
        {
            if (bindSurface.IsOpen) bindSurface.Close();
            else bindSurface.Open(bind, MenuOpenFocus.Surface);
        };
        buttons.Children.Add(bind);

        var deleteButton = IconButton(LucideIconKind.Trash2, _t("CenterDelete"));
        deleteButton.Click += (_, _) => AskDelete(
            buttons,
            async () => { await _deleteScript(row); ReloadScripts(); },
            ReloadScripts);
        buttons.Children.Add(deleteButton);

        var subtitle = string.Join(" · ", new[]
        {
            row.Schedule,
            row.Binding,
            row.Running ? _t("ScRunning") : "",
        }.Where(part => !string.IsNullOrEmpty(part)));

        return Row(row.File, subtitle, buttons);
    }

    private static Control Row(string title, string subtitle, Control actions)
    {
        var surface = new YopetSurface
        {
            Padding = new Thickness(9, 7, 8, 7),
            // 固定最小高度 = 确认控件自然高度（36）+ 上下内边距，删除确认出现时行高不跳
            MinHeight = 50,
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") },
        };

        var grid = (Grid)surface.Child!;

        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            TextWrapping = TextWrapping.NoWrap,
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

    /// <summary>
    /// 删除确认：把这一行的操作区就地换成 Arc ConfirmMorph（右侧，和图标同位置），
    /// 再点一次「删除」才执行；取消则重建行。不隐藏标题、不弹窗。
    /// </summary>
    private void AskDelete(StackPanel actions, Func<Task> action, Action reload)
    {
        var confirm = new TKCode.Arc.ConfirmMorph
        {
            Label = "",
            Icon = Lucide.Geometry(LucideIconKind.Trash2),
            Prompt = _t("CenterDeleteConfirm"),
            ConfirmLabel = _t("CenterDeleteYes"),
            CancelLabel = _t("CenterCancel"),
            Tone = ConfirmMorphTone.Danger,
            ConfirmMode = ConfirmMorphMode.Press,
            ConfirmAction = action,
            VerticalAlignment = VerticalAlignment.Center,
            // 不要压 Height：ConfirmMorph 的内容本身就是 36 高，压到 30 会把上下边框裁掉
            MinHeight = 0,
            Padding = new Thickness(10, 0, 10, 0),
            FontSize = 11,
        };

        actions.Children.Clear();
        actions.Children.Add(confirm);
        Avalonia.Threading.Dispatcher.UIThread.Post(confirm.Ask);

        // 取消 / 超时关闭后恢复原来的图标按钮
        confirm.Cancelled += (_, _) => reload();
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
            // 不换行、超出就省略：删除确认把操作区撑宽时，行高不会跳
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(block, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        return block;
    }
}
