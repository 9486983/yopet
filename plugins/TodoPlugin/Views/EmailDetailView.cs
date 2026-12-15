using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using TodoPlugin.Workspace;

namespace TodoPlugin.Views;

/// <summary>
/// 右侧独立邮件详情：当邮件还没有对应 DevOps 票据时，邮件本身就是主体。
/// 顶部明确提示「DevOps 出现相关票据后会自动绑定」。
/// </summary>
public sealed class EmailDetailView : UserControl
{
    public EmailDetailView(
        WorkspaceEmail email,
        Func<string, string> localize,
        Func<string, Task> openUrl,
        Action? onCollapse = null)
    {
        var t = localize ?? throw new ArgumentNullException(nameof(localize));

        var content = new StackPanel { Spacing = 10 };

        // ── 顶部：徽标 + 打开邮件 ──
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        badges.Children.Add(WorkspaceUi.Icon(LucideIconKind.Mail, 15, ArcDesignTokenKind.Accent));
        badges.Children.Add(WorkspaceUi.MakeBadge(t("BadgeEmail"), BadgeTone.Info, BadgeSize.Medium));
        if (!string.IsNullOrWhiteSpace(email.Category))
            badges.Children.Add(WorkspaceUi.MakeBadge(email.Category, WorkspaceUi.CategoryTone(email.Category), BadgeSize.Medium));
        if (!string.IsNullOrWhiteSpace(email.Status))
            badges.Children.Add(WorkspaceUi.MakeBadge(email.Status, WorkspaceUi.EmailStatusTone(email.Status), BadgeSize.Medium));
        if (email.Focus)
            badges.Children.Add(WorkspaceUi.MakeBadge(t("BadgeFocus"), BadgeTone.Warning, BadgeSize.Medium));

        var openButton = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    WorkspaceUi.Icon(LucideIconKind.ExternalLink, 12, ArcDesignTokenKind.TextSecondary),
                    WorkspaceUi.Text(t("OpenEmail"), ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeXS),
                },
            },
        };
        openButton.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(email.Link)) await openUrl(email.Link);
        };

        var topActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (onCollapse is not null)
        {
            var collapseButton = new TKCode.Arc.Button
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        WorkspaceUi.Icon(LucideIconKind.PanelRightClose, 12, ArcDesignTokenKind.TextSecondary),
                        WorkspaceUi.Text(t("CollapseDetail"), ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS),
                    },
                },
            };
            ToolTip.SetTip(collapseButton, t("CollapseDetailTip"));
            collapseButton.Click += (_, _) => onCollapse();
            topActions.Children.Add(collapseButton);
        }
        topActions.Children.Add(openButton);

        Grid.SetColumn(badges, 0);
        Grid.SetColumn(topActions, 1);
        top.Children.Add(badges);
        top.Children.Add(topActions);
        content.Children.Add(top);

        // ── 主题 ──
        var subject = WorkspaceUi.Text(email.Subject, ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeXL, semibold: true, wrap: true);
        content.Children.Add(subject);

        // ── 发件人 / 时间 ──
        var meta = new WrapPanel { Orientation = Orientation.Horizontal };
        var fromName = WorkspaceEntryCard.DisplayName(email.From);
        var fromPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Margin = new Thickness(0, 0, 12, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        fromPanel.Children.Add(new TKCode.Arc.Avatar
        {
            DisplayName = string.IsNullOrWhiteSpace(fromName) ? "?" : fromName,
            Size = AvatarSize.Small,
        });
        var fromDisplay = (email.From ?? "").Trim();
        if (fromDisplay.Length == 0) fromDisplay = email.FromAddress;
        else if (!string.IsNullOrWhiteSpace(email.FromAddress)
                 && !fromDisplay.Contains('@')
                 && !fromDisplay.Contains(email.FromAddress, StringComparison.OrdinalIgnoreCase))
            fromDisplay += " <" + email.FromAddress + ">";
        fromPanel.Children.Add(WorkspaceUi.Text(
            fromDisplay,
            ArcDesignTokenKind.TextSecondary,
            ArcDesignTokenKind.TypeXS));
        meta.Children.Add(fromPanel);
        if (email.Date is { } date)
            meta.Children.Add(WorkspaceUi.MetaItem(LucideIconKind.Clock, WorkspaceUi.FormatTime(date, "yyyy-MM-dd HH:mm")));
        if (email.AttachmentCount > 0)
            meta.Children.Add(WorkspaceUi.MetaItem(LucideIconKind.Paperclip, string.Format(t("AttachmentCountFmt"), email.AttachmentCount)));
        if (email.Tags.Count > 0)
        {
            foreach (var tag in email.Tags.Take(6))
                meta.Children.Add(WorkspaceUi.Chip(tag));
        }
        content.Children.Add(meta);

        // ── 没有票据时的提示 ──
        var alert = new TKCode.Arc.Alert
        {
            Title = t("EmailNoTicketTitle"),
            Tone = AlertTone.Info,
            IsOpen = true,
            Content = WorkspaceUi.Text(t("EmailNoTicketDesc"), ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeSM, wrap: true),
        };
        content.Children.Add(alert);

        // ── 摘要 / 行动 ──
        var summaryText = !string.IsNullOrWhiteSpace(email.SummaryText) ? email.SummaryText : email.OneLine;
        if (!string.IsNullOrWhiteSpace(summaryText))
            content.Children.Add(SectionCard(t("SectionSummary"), WorkspaceUi.SelectableText(summaryText, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeSM)));

        if (!string.IsNullOrWhiteSpace(email.Action))
            content.Children.Add(SectionCard(t("SectionAction"), WorkspaceUi.SelectableText(email.Action, ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeSM)));

        var statusParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(email.Status)) statusParts.Add(email.Status);
        if (!string.IsNullOrWhiteSpace(email.StatusNote)) statusParts.Add(email.StatusNote);
        if (!string.IsNullOrWhiteSpace(email.NeedMe)) statusParts.Add(string.Format(t("NeedMeFmt"), email.NeedMe));
        if (statusParts.Count > 0)
            content.Children.Add(SectionCard(t("SectionStatus"), WorkspaceUi.Text(string.Join(" · ", statusParts), ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeSM, wrap: true)));

        if (!string.IsNullOrWhiteSpace(email.FocusReason))
            content.Children.Add(SectionCard(t("SectionFocusReason"), WorkspaceUi.Text(email.FocusReason, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeSM, wrap: true)));

        // ── 邮件正文 ──
        var bodyHeader = WorkspaceUi.Text(t("SectionMailBody"), ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS, semibold: true);
        content.Children.Add(bodyHeader);
        content.Children.Add(WorkspaceUi.Panel(
            WorkspaceUi.SelectableText(
                string.IsNullOrWhiteSpace(email.Body) ? t("MailBodyEmpty") : email.Body,
                ArcDesignTokenKind.TextSecondary,
                ArcDesignTokenKind.TypeSM),
            12));

        if (!string.IsNullOrWhiteSpace(email.Engine))
        {
            var engine = WorkspaceUi.Text(t("EngineLine") + email.Engine, ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS);
            content.Children.Add(engine);
        }

        Content = new ScrollArea
        {
            Content = content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
    }

    private static Control SectionCard(string title, Control body)
    {
        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(WorkspaceUi.Text(title, ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS, semibold: true));
        stack.Children.Add(body);
        return WorkspaceUi.Panel(stack, 10);
    }
}
