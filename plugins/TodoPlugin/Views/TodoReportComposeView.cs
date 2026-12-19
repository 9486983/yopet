using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using TodoPlugin.Workspace;
using yopet.UI.Components;

namespace TodoPlugin.Views;

/// <summary>处理汇报邮件的撰写页：展示已勾选条目，填写收件人 / 抄送 / 主题 / 正文，点击发送。</summary>
public sealed class TodoReportComposeView : YopetPageView
{
    /// <summary>汇报撰写页字段多，比默认弹窗宽一档。</summary>
    protected override double PageWidth => 480;

    private readonly IReadOnlyList<WorkspaceEntry> _entries;
    private readonly Func<string, string> _t;
    private readonly Func<ReportEmail, Task<SendMailResult>> _send;
    private readonly Action<ReportEmail, SendMailResult>? _onFinished;

    private readonly TKCode.Arc.Input _to;
    private readonly TKCode.Arc.Input _cc;
    private readonly TKCode.Arc.Input _subject;
    private readonly TKCode.Arc.Textarea _body;
    private readonly TextBlock _error;
    private readonly TKCode.Arc.Button _sendButton;
    private readonly string _myEmail;

    public TodoReportComposeView(
        IReadOnlyList<WorkspaceEntry> entries,
        string? myEmail,
        Func<string, string> localize,
        Func<ReportEmail, Task<SendMailResult>> send,
        Action<ReportEmail, SendMailResult>? onFinished = null)
    {
        _entries = entries ?? throw new ArgumentNullException(nameof(entries));
        _t = localize ?? throw new ArgumentNullException(nameof(localize));
        _send = send ?? throw new ArgumentNullException(nameof(send));
        _onFinished = onFinished;
        _myEmail = myEmail ?? "";

        var selectedPanel = BuildSelectedPanel();
        selectedPanel.Margin = new Thickness(0, 0, 0, 6);

        _to = new TKCode.Arc.Input
        {
            Label = _t("ComposeToLabel"),
            Placeholder = _t("ComposeToPlaceholder"),
        };
        AutomationProperties.SetName(_to, _t("ComposeToLabel"));

        _cc = new TKCode.Arc.Input
        {
            Label = _t("ComposeCcLabel"),
            Placeholder = _t("ComposeCcPlaceholder"),
        };
        AutomationProperties.SetName(_cc, _t("ComposeCcLabel"));

        _subject = new TKCode.Arc.Input
        {
            Label = _t("ComposeSubjectLabel"),
            Text = ReportEmailBuilder.DefaultSubject(DateTimeOffset.Now),
        };
        AutomationProperties.SetName(_subject, _t("ComposeSubjectLabel"));

        _body = new TKCode.Arc.Textarea
        {
            Label = _t("ComposeBodyLabel"),
            Placeholder = _t("ComposeBodyPlaceholder"),
            FrameHeight = 140,
            IsResizable = false,
        };
        AutomationProperties.SetName(_body, _t("ComposeBodyLabel"));
        _body.AddHandler(
            PointerPressedEvent,
            (_, _) => _body.Focus(),
            RoutingStrategies.Tunnel);

        var hint = new TextBlock
        {
            Text = _t("ComposeHint"),
            TextWrapping = TextWrapping.Wrap,
        };
        ArcTokens.Bind(hint, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        ArcTokens.Bind(hint, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);

        _error = new TextBlock
        {
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
        };
        ArcTokens.Bind(_error, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);
        ArcTokens.Bind(_error, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeSM);

        var form = new StackPanel { Spacing = 4 };
        form.Children.Add(selectedPanel);
        form.Children.Add(_to);
        form.Children.Add(_cc);
        form.Children.Add(_subject);
        form.Children.Add(_body);
        form.Children.Add(hint);
        form.Children.Add(_error);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var cancel = YopetActions.Ghost(_t("Cancel"));
        cancel.Click += (_, _) => CloseSelf();
        actions.Children.Add(cancel);

        _sendButton = YopetActions.Primary(_t("ComposeSend"), LucideIconKind.Send);
        _sendButton.Click += async (_, _) => await SendAsync();
        actions.Children.Add(_sendButton);

        Content = new YopetDialogCard
        {
            Title = _t("ComposeTitle"),
            Icon = LucideIconKind.MailPlus,
            Compact = true,
            Body = new ScrollViewer
            {
                Content = form,
                MaxHeight = 520,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            Actions = actions,
        };

        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(
            () =>
            {
                if (TopLevel.GetTopLevel(this) is Window window)
                {
                    window.Activate();
                    _to.Focus();
                }
            },
            DispatcherPriority.Loaded);
    }

    private Control BuildSelectedPanel()
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var count = WorkspaceUi.Text(
            string.Format(_t("ComposeSelectedItems"), _entries.Count),
            ArcDesignTokenKind.TextSecondary,
            ArcDesignTokenKind.TypeXS,
            semibold: true);
        Grid.SetColumn(count, 0);
        header.Children.Add(count);

        var fill = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 22,
            MinHeight = 0,
            Padding = new Thickness(6, 0, 6, 0),
            Content = WorkspaceUi.Text(_t("ComposeFillAssignees"), ArcDesignTokenKind.Accent, ArcDesignTokenKind.TypeXS),
        };
        fill.Click += (_, _) =>
        {
            var suggested = ReportEmailBuilder.SuggestRecipients(_entries, _myEmail);
            if (suggested.Count == 0)
            {
                ShowError(_t("ComposeNoAssignees"));
                return;
            }

            _to.Text = string.Join("; ", suggested);
            HideError();
        };
        Grid.SetColumn(fill, 1);
        header.Children.Add(fill);

        var rows = new StackPanel { Spacing = 3 };
        foreach (var entry in _entries)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
            };

            if (entry.Ticket is { } ticket)
            {
                if (!string.IsNullOrWhiteSpace(ticket.WorkItemType))
                    row.Children.Add(WorkspaceUi.MakeBadge(ticket.WorkItemType, WorkspaceUi.TypeTone(ticket.WorkItemType)));
                if (!string.IsNullOrWhiteSpace(ticket.State))
                    row.Children.Add(WorkspaceUi.MakeBadge(ticket.State, WorkspaceUi.StateTone(ticket.State)));
                row.Children.Add(WorkspaceUi.Text("#" + ticket.Id, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS, semibold: true));
            }
            else
            {
                row.Children.Add(WorkspaceUi.Icon(LucideIconKind.Mail, 11, ArcDesignTokenKind.Accent));
            }

            var title = WorkspaceUi.Text(entry.Title, ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeXS);
            title.MaxWidth = 320;
            row.Children.Add(title);
            rows.Children.Add(row);
        }

        var scroll = new ScrollViewer
        {
            Content = rows,
            MaxHeight = 86,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var panel = new StackPanel { Spacing = 5 };
        panel.Children.Add(header);
        panel.Children.Add(scroll);
        var border = WorkspaceUi.Panel(panel, 9);
        border.Margin = new Thickness(0, 0, 0, 4);
        return border;
    }

    private async Task SendAsync()
    {
        HideError();

        var report = ReportEmailBuilder.Build(
            _entries,
            _to.Text,
            _cc.Text,
            _subject.Text,
            _body.Text,
            DateTimeOffset.Now);

        if (report.To.Count == 0)
        {
            ShowError(_t("RecipientsRequired"));
            return;
        }

        _sendButton.IsEnabled = false;
        _sendButton.IsLoading = true;
        try
        {
            var result = await _send(report);
            if (result.Sent || result.DraftOpened)
            {
                _onFinished?.Invoke(report, result);
                CloseSelf();
                return;
            }

            ShowError(string.IsNullOrWhiteSpace(result.Message) ? _t("MailSendFailedTitle") : result.Message);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _sendButton.IsEnabled = true;
            _sendButton.IsLoading = false;
        }
    }

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }

    private void HideError()
    {
        _error.IsVisible = false;
    }

    private void CloseSelf()
    {
        if (TopLevel.GetTopLevel(this) is Window window) window.Close();
    }
}
