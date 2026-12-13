using Automation.Programs;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.Sdk;
using yopet.UI.Components;

namespace Automation.Views;

/// <summary>
/// 程序规则编辑器 —— 面向非开发者的极简表单：
/// 选一个程序、填两个时间，剩下全部走默认值；参数 / 工作目录 / 关闭方式折叠在「更多选项」里。
/// </summary>
public sealed class ProgramEditorView : IDialogView<ScheduleRule?>
{
    private readonly TaskCompletionSource<ScheduleRule?> _result = new();
    private readonly ScheduleRule? _original;
    private readonly Func<string, string> _t;

    private readonly TKCode.Arc.Input _name;
    private readonly TKCode.Arc.Input _path;
    private readonly TKCode.Arc.Select _mode;
    private readonly TKCode.Arc.Input _start;
    private readonly TKCode.Arc.Input _stop;
    private readonly TKCode.Arc.Input _args;
    private readonly TKCode.Arc.Input _workDir;
    private readonly TKCode.Arc.Select _stopStyle;
    private readonly TextBlock _error;
    private readonly StackPanel _advanced;
    private readonly Border _stopRow;

    public ProgramEditorView(ScheduleRule? existing, Func<string, string> localize)
    {
        _original = existing;
        _t = localize;

        _name = new TKCode.Arc.Input
        {
            Label = _t("EdName"),
            Placeholder = _t("EdNameHint"),
            Text = existing?.Name ?? "",
        };

        _path = new TKCode.Arc.Input
        {
            Label = _t("EdProgram"),
            Placeholder = _t("EdProgramHint"),
            Text = existing?.Path ?? "",
        };

        var browse = YopetActions.Secondary(_t("EdPick"), ControlSize.Small, LucideIconKind.FolderOpen);
        browse.Click += async (_, _) => await PickProgramAsync();

        var pathRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_path, 0);
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(_path);
        pathRow.Children.Add(browse);

        _mode = new TKCode.Arc.Select
        {
            Label = _t("EdMode"),
            ItemsSource = new[]
            {
                new SelectOption("window", _t("EdModeWindow")),
                new SelectOption("once", _t("EdModeOnce")),
            },
            SelectedValue = existing?.Mode == ScheduleMode.Once ? "once" : "window",
        };
        _mode.SelectionChanged += (_, _) => UpdateModeVisibility();

        _start = new TKCode.Arc.Input
        {
            Label = _t("EdStart"),
            Placeholder = "09:00",
            Text = existing?.StartTime ?? "",
        };
        _stop = new TKCode.Arc.Input
        {
            Label = _t("EdStop"),
            Placeholder = "18:00",
            Text = existing?.StopTime ?? "",
        };

        var timeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 10 };
        Grid.SetColumn(_start, 0);
        Grid.SetColumn(_stop, 1);
        timeRow.Children.Add(_start);
        timeRow.Children.Add(_stop);
        _stopRow = new Border { Child = timeRow, Background = Brushes.Transparent };

        _args = new TKCode.Arc.Input
        {
            Label = _t("EdArgs"),
            Placeholder = _t("EdArgsHint"),
            Text = existing?.Arguments ?? "",
        };

        _workDir = new TKCode.Arc.Input
        {
            Label = _t("EdWorkDir"),
            Placeholder = _t("EdWorkDirHint"),
            Text = existing?.WorkingDir ?? "",
        };

        _stopStyle = new TKCode.Arc.Select
        {
            Label = _t("EdStopStyle"),
            ItemsSource = new[]
            {
                new SelectOption("close", _t("EdStopStyleClose")),
                new SelectOption("kill", _t("EdStopStyleKill")),
            },
            SelectedValue = "close",
        };

        _advanced = new StackPanel
        {
            Spacing = 10,
            IsVisible = false,
            Children = { _args, _workDir, _stopStyle },
        };

        var more = YopetActions.Ghost(_t("EdMore"), LucideIconKind.ChevronDown);
        more.HorizontalAlignment = HorizontalAlignment.Left;
        more.Click += (_, _) =>
        {
            _advanced.IsVisible = !_advanced.IsVisible;
            if (_advanced.IsVisible) _advanced.Opacity = 1;
        };

        _error = new TextBlock
        {
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
        };
        ArcTokens.Bind(_error, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);

        var body = new StackPanel
        {
            Spacing = 12,
            Children = { _name, pathRow, _mode, _stopRow, _error, more, _advanced },
        };

        var save = YopetActions.Primary(_t("EdSave"), LucideIconKind.Check);
        save.Click += (_, _) => Save();

        var cancel = YopetActions.Ghost(_t("EdCancel"), LucideIconKind.X);
        cancel.Click += (_, _) => Cancel();

        var card = new YopetDialogCard
        {
            Title = existing == null ? _t("EdTitleNew") : _t("EdTitleEdit"),
            Icon = LucideIconKind.CalendarClock,
            Compact = true,
            Width = 372,
            Body = new ScrollViewer
            {
                Content = body,
                MaxHeight = 380,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
            Actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { cancel, save },
            },
        };

        View = card;
        UpdateModeVisibility();
    }

    public Control View { get; }

    public DialogViewOptions Options { get; } = new();

    public Task<ScheduleRule?> Result => _result.Task;

    public void Cancel() => _result.TrySetResult(null);

    private void UpdateModeVisibility()
    {
        var window = (_mode.SelectedValue as string) != "once";
        _stopRow.IsVisible = window;
        if (window && string.IsNullOrWhiteSpace(_stop.Text) && string.IsNullOrWhiteSpace(_original?.StopTime))
            _stop.Text = "18:00";
        if (string.IsNullOrWhiteSpace(_start.Text) && string.IsNullOrWhiteSpace(_original?.StartTime))
            _start.Text = "09:00";
    }

    private async Task PickProgramAsync()
    {
        var top = TopLevel.GetTopLevel(View);
        if (top is null) return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _t("EdPick"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(_t("EdFileTypes"))
                {
                    Patterns = new[] { "*.exe", "*.bat", "*.cmd", "*.lnk" },
                },
            },
        });

        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (string.IsNullOrWhiteSpace(path)) return;

        _path.Text = path;
        if (string.IsNullOrWhiteSpace(_name.Text))
            _name.Text = Path.GetFileNameWithoutExtension(path);
    }

    private void Save()
    {
        var path = (_path.Text ?? "").Trim();
        if (path.Length == 0)
        {
            Fail(_t("EdErrPath"));
            return;
        }

        var mode = (_mode.SelectedValue as string) == "once" ? ScheduleMode.Once : ScheduleMode.Window;

        var start = ScheduleRule.NormalizeTime(_start.Text);
        if (start is null)
        {
            Fail(_t("EdErrStart"));
            return;
        }

        string? stop = null;
        if (mode == ScheduleMode.Window)
        {
            stop = ScheduleRule.NormalizeTime(_stop.Text);
            if (stop is null)
            {
                Fail(_t("EdErrStop"));
                return;
            }
        }

        var name = (_name.Text ?? "").Trim();
        if (name.Length == 0) name = Path.GetFileNameWithoutExtension(path);

        _result.TrySetResult(new ScheduleRule
        {
            Id = _original?.Id ?? Guid.NewGuid().ToString("N"),
            Name = name,
            Path = path,
            Arguments = (_args.Text ?? "").Trim(),
            WorkingDir = (_workDir.Text ?? "").Trim(),
            Mode = mode,
            StartTime = start,
            StopTime = stop ?? "",
            Enabled = _original?.Enabled ?? true,
        });
    }

    private void Fail(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }
}
