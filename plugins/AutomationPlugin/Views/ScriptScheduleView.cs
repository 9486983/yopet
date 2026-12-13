using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.Sdk;
using yopet.UI.Components;

namespace Automation.Views;

/// <summary>脚本定时设置的结果：Expression 为空表示取消定时。</summary>
public sealed record ScriptSchedule(string Expression, string Args);

/// <summary>
/// 脚本定时设置 —— 和「定时程序」同一套思路：不让人写 cron，只选频率 + 填时间。
/// </summary>
public sealed class ScriptScheduleView : IDialogView<ScriptSchedule?>
{
    private static readonly string[] TimeFormats = { "H:mm", "HH:mm" };

    private readonly TaskCompletionSource<ScriptSchedule?> _result = new();
    private readonly Func<string, string> _t;

    private readonly TKCode.Arc.Select _kind;
    private readonly TKCode.Arc.Input _time;
    private readonly TKCode.Arc.Input _amount;
    private readonly TKCode.Arc.Select _unit;
    private readonly TKCode.Arc.Input _args;
    private readonly Border _timeRow;
    private readonly Border _intervalRow;
    private readonly TextBlock _error;

    public ScriptScheduleView(
        string scriptName,
        string currentExpression,
        string currentArgs,
        Func<string, string> localize)
    {
        _t = localize;

        var (kind, time, amount, unit) = Parse(currentExpression);

        _kind = new TKCode.Arc.Select
        {
            Label = _t("ScFrequency"),
            ItemsSource = new[]
            {
                new SelectOption("off", _t("ScOff")),
                new SelectOption("daily", _t("ScDaily")),
                new SelectOption("interval", _t("ScInterval")),
            },
            SelectedValue = kind,
        };
        _kind.SelectionChanged += (_, _) => UpdateVisibility();

        _time = new TKCode.Arc.Input
        {
            Label = _t("ScTime"),
            Placeholder = "09:00",
            Text = time,
        };
        _timeRow = new Border { Child = _time, Background = Brushes.Transparent };

        _amount = new TKCode.Arc.Input
        {
            Label = _t("ScEvery"),
            Placeholder = "30",
            Text = amount,
        };
        _unit = new TKCode.Arc.Select
        {
            Label = _t("ScUnit"),
            ItemsSource = new[]
            {
                new SelectOption("minute", _t("ScMinutes")),
                new SelectOption("hour", _t("ScHours")),
            },
            SelectedValue = unit,
        };
        var interval = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 10 };
        Grid.SetColumn(_amount, 0);
        Grid.SetColumn(_unit, 1);
        interval.Children.Add(_amount);
        interval.Children.Add(_unit);
        _intervalRow = new Border { Child = interval, Background = Brushes.Transparent };

        _args = new TKCode.Arc.Input
        {
            Label = _t("ScArgs"),
            Placeholder = _t("ScArgsHint"),
            Text = currentArgs,
        };

        _error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        ArcTokens.Bind(_error, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);

        var body = new StackPanel
        {
            Spacing = 12,
            Children = { _kind, _timeRow, _intervalRow, _args, _error },
        };

        var save = YopetActions.Primary(_t("EdSave"), LucideIconKind.Check);
        save.Click += (_, _) => Save();

        var cancel = YopetActions.Ghost(_t("EdCancel"), LucideIconKind.X);
        cancel.Click += (_, _) => Cancel();

        var card = new YopetDialogCard
        {
            Title = string.Format(_t("ScTitle"), scriptName),
            Icon = LucideIconKind.CalendarClock,
            Compact = true,
            Width = 352,
            Body = body,
            Actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { cancel, save },
            },
        };

        View = card;
        UpdateVisibility();
    }

    public Control View { get; }

    public DialogViewOptions Options { get; } = new();

    public Task<ScriptSchedule?> Result => _result.Task;

    public void Cancel() => _result.TrySetResult(null);

    private void UpdateVisibility()
    {
        var kind = _kind.SelectedValue as string ?? "off";
        _timeRow.IsVisible = kind == "daily";
        _intervalRow.IsVisible = kind == "interval";
        if (kind == "daily" && string.IsNullOrWhiteSpace(_time.Text)) _time.Text = "09:00";
        if (kind == "interval" && string.IsNullOrWhiteSpace(_amount.Text)) _amount.Text = "30";
    }

    private void Save()
    {
        var kind = _kind.SelectedValue as string ?? "off";
        var args = (_args.Text ?? "").Trim();

        if (kind == "off")
        {
            _result.TrySetResult(new ScriptSchedule("", args));
            return;
        }

        if (kind == "daily")
        {
            var raw = (_time.Text ?? "").Trim();
            if (!TimeOnly.TryParseExact(raw, TimeFormats, out var at))
            {
                Fail(_t("EdErrStart"));
                return;
            }
            _result.TrySetResult(new ScriptSchedule($"{at.Minute} {at.Hour} * * *", args));
            return;
        }

        if (!int.TryParse((_amount.Text ?? "").Trim(), out var amount) || amount <= 0)
        {
            Fail(_t("ScErrEvery"));
            return;
        }

        var unit = _unit.SelectedValue as string == "hour" ? "h" : "m";
        var minutes = unit == "h" ? amount * 60 : amount;
        _result.TrySetResult(new ScriptSchedule($"{minutes}m", args));
    }

    private static (string Kind, string Time, string Amount, string Unit) Parse(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return ("off", "", "", "minute");

        var interval = System.Text.RegularExpressions.Regex.Match(expression.Trim(), @"^(\d+)\s*([smh])$");
        if (interval.Success)
        {
            var n = int.Parse(interval.Groups[1].Value);
            var unit = interval.Groups[2].Value;
            if (unit == "s") return ("interval", "", "1", "minute");
            return unit == "h" ? ("interval", "", n.ToString(), "hour") : ("interval", "", n.ToString(), "minute");
        }

        var daily = System.Text.RegularExpressions.Regex.Match(expression.Trim(), @"^(\d+)\s+(\d+)\s+\*\s+\*\s+\*$");
        if (daily.Success)
        {
            var minute = int.Parse(daily.Groups[1].Value);
            var hour = int.Parse(daily.Groups[2].Value);
            return ("daily", $"{hour:00}:{minute:00}", "", "minute");
        }

        return ("off", "", "", "minute");
    }

    private void Fail(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }
}
