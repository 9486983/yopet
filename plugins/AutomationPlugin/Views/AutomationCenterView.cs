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

/// <summary>
/// 自动化中心 —— 右键菜单唯一入口。
/// 上半部分直接管定时程序（运行 / 停止 / 编辑），下半部分通往脚本库与快速运行。
/// </summary>
public sealed class AutomationCenterView : UserControl
{
    private readonly Func<IReadOnlyList<CenterRow>> _load;
    private readonly Func<CenterRow, Task> _run;
    private readonly Func<CenterRow, Task> _stop;
    private readonly Func<CenterRow, Task> _edit;
    private readonly Func<Task> _add;
    private readonly Func<Task> _manage;
    private readonly Func<Task> _openScripts;
    private readonly Func<Task> _quickRun;
    private readonly Func<string, string> _t;

    private readonly StackPanel _rows;

    public AutomationCenterView(
        Func<IReadOnlyList<CenterRow>> load,
        Func<CenterRow, Task> run,
        Func<CenterRow, Task> stop,
        Func<CenterRow, Task> edit,
        Func<Task> add,
        Func<Task> manage,
        Func<Task> openScripts,
        Func<Task> quickRun,
        Func<string, string> localize)
    {
        _load = load;
        _run = run;
        _stop = stop;
        _edit = edit;
        _add = add;
        _manage = manage;
        _openScripts = openScripts;
        _quickRun = quickRun;
        _t = localize;

        Width = 360;

        _rows = new StackPanel { Spacing = 6 };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var headerText = SectionTitle(_t("CenterPrograms"));
        var addButton = ArcActions.Ghost(_t("CenterAdd"), LucideIconKind.Plus);
        addButton.Click += async (_, _) => { await _add(); Reload(); };
        Grid.SetColumn(headerText, 0);
        Grid.SetColumn(addButton, 1);
        header.Children.Add(headerText);
        header.Children.Add(addButton);

        var manageButton = ArcActions.Ghost(_t("CenterManage"), LucideIconKind.Settings2);
        manageButton.Click += async (_, _) => { await _manage(); Reload(); };

        var scriptsHeader = SectionTitle(_t("CenterScripts"));
        var openLibrary = ArcActions.Secondary(_t("CenterOpenLibrary"), ControlSize.Small, LucideIconKind.FileText);
        openLibrary.Click += async (_, _) => await _openScripts();
        var quickRunButton = ArcActions.Secondary(_t("CenterQuickRun"), ControlSize.Small, LucideIconKind.Zap);
        quickRunButton.Click += async (_, _) => await _quickRun();

        var scriptButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { openLibrary, quickRunButton },
        };

        var hint = Muted(_t("CenterScriptsHint"), 10);

        var divider = new Border { Height = 1, Margin = new Thickness(0, 4, 0, 0) };
        ArcTokens.Bind(divider, Border.BackgroundProperty, ArcDesignTokenKind.BorderSubtle);

        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                header,
                _rows,
                manageButton,
                divider,
                scriptsHeader,
                scriptButtons,
                hint,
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
                MaxHeight = 340,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };

        Content = card;
        Reload();
    }

    private void Reload()
    {
        _rows.Children.Clear();

        var items = _load();
        if (items.Count == 0)
        {
            _rows.Children.Add(Muted(_t("CenterEmpty"), 11));
            _rows.Children.Add(Muted(_t("CenterEmptyHint"), 10));
            return;
        }

        foreach (var row in items)
            _rows.Children.Add(BuildRow(row));
    }

    private Control BuildRow(CenterRow row)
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
            Text = row.Name,
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(name, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        text.Children.Add(name);
        text.Children.Add(Muted($"{row.Time} · {row.Status}", 9));

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (row.Running)
        {
            var stop = IconButton(LucideIconKind.Square);
            ToolTip.SetTip(stop, _t("CenterStop"));
            stop.Click += async (_, _) => { await _stop(row); Reload(); };
            buttons.Children.Add(stop);
        }
        else
        {
            var run = IconButton(LucideIconKind.Play);
            ToolTip.SetTip(run, _t("CenterRun"));
            run.Click += async (_, _) => { await _run(row); Reload(); };
            buttons.Children.Add(run);
        }

        var edit = IconButton(LucideIconKind.Pencil);
        ToolTip.SetTip(edit, _t("CenterEdit"));
        edit.Click += async (_, _) => { await _edit(row); Reload(); };
        buttons.Children.Add(edit);

        Grid.SetColumn(text, 0);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(text);
        grid.Children.Add(buttons);
        return surface;
    }

    private static TKCode.Arc.Button IconButton(LucideIconKind kind)
    {
        var icon = new LucideIcon { Kind = kind, Size = 13 };
        ArcTokens.Bind(icon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        return new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = icon,
            Width = 28,
            Height = 24,
            Padding = new Thickness(0),
        };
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
