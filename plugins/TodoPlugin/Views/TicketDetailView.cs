using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using TodoPlugin.Devops;
using TodoPlugin.Workspace;

namespace TodoPlugin.Views;

/// <summary>右侧票据详情：头部信息 + 「描述 / 评论 / 关联邮件」三个标签页。</summary>
public sealed class TicketDetailView : UserControl
{
    public TicketDetailView(
        DevopsTicket ticket,
        IReadOnlyList<WorkspaceEmail> linkedEmails,
        IReadOnlyList<TicketEmailLink> links,
        Func<string, string> localize,
        Func<string, Task> openUrl,
        Action? onCollapse = null)
    {
        var t = localize ?? throw new ArgumentNullException(nameof(localize));
        _ = openUrl;

        // 整个右侧详情共用外层滚动：头部信息 + 标签页内容一起滚动，
        // 避免标签页内部 ScrollArea 被 ContentPresenter 以无限高度测量导致无法滚动。
        var root = new StackPanel
        {
            Spacing = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        // ── 顶部：徽标 + 打开链接 ──
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrWhiteSpace(ticket.WorkItemType))
            badges.Children.Add(WorkspaceUi.MakeBadge(ticket.WorkItemType, WorkspaceUi.TypeTone(ticket.WorkItemType), BadgeSize.Medium));
        badges.Children.Add(WorkspaceUi.Text("#" + ticket.Id, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeSM, semibold: true));
        if (!string.IsNullOrWhiteSpace(ticket.State))
            badges.Children.Add(WorkspaceUi.MakeBadge(ticket.State, WorkspaceUi.StateTone(ticket.State), BadgeSize.Medium));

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
                    WorkspaceUi.Text(t("OpenInDevops"), ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeXS),
                },
            },
        };
        openButton.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(ticket.Url)) await openUrl(ticket.Url);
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
        root.Children.Add(top);

        // ── 标题 ──
        var title = WorkspaceUi.Text(ticket.Title, ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeXL, semibold: true, wrap: true);
        title.Margin = new Thickness(0, 10, 0, 0);
        root.Children.Add(title);

        // ── 元信息 + 标签 ──
        var metaPanel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 10, 0, 0) };
        var meta = new WrapPanel { Orientation = Orientation.Horizontal };

        var assignee = string.IsNullOrWhiteSpace(ticket.AssignedTo) ? t("Unassigned") : ticket.AssignedTo;
        var assigneePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Margin = new Thickness(0, 0, 12, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        assigneePanel.Children.Add(new TKCode.Arc.Avatar
        {
            DisplayName = assignee,
            Size = AvatarSize.Small,
        });
        assigneePanel.Children.Add(WorkspaceUi.Text(assignee, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS));
        meta.Children.Add(assigneePanel);

        if (ticket.ChangedAt is { } changed)
            meta.Children.Add(WorkspaceUi.MetaItem(LucideIconKind.Clock, t("UpdatedLabel") + " " + WorkspaceUi.FormatTime(changed)));
        if (ticket.CreatedAt is { } created)
            meta.Children.Add(WorkspaceUi.MetaItem(LucideIconKind.CalendarClock, t("CreatedLabel") + " " + WorkspaceUi.FormatTime(created, "yyyy-MM-dd")));
        if (ticket.DueAt is { } due)
            meta.Children.Add(WorkspaceUi.MetaItem(LucideIconKind.CalendarClock, t("DueLabel") + " " + WorkspaceUi.FormatTime(due, "yyyy-MM-dd")));
        if (!string.IsNullOrWhiteSpace(ticket.AreaPath))
            meta.Children.Add(WorkspaceUi.MetaItem(LucideIconKind.Layers, ticket.AreaPath));
        if (!string.IsNullOrWhiteSpace(ticket.IterationPath) && ticket.IterationPath != ticket.AreaPath)
            meta.Children.Add(WorkspaceUi.MetaItem(LucideIconKind.GitBranch, ticket.IterationPath));

        var extras = new List<string>();
        var priority = WorkspaceUi.PriorityLabel(ticket.Priority);
        if (priority.Length > 0) extras.Add(t("PriorityLabelShort") + " " + priority);
        if (!string.IsNullOrWhiteSpace(ticket.Severity)) extras.Add(t("SeverityLabel") + " " + ticket.Severity);
        if (extras.Count > 0)
            meta.Children.Add(WorkspaceUi.MetaItem(LucideIconKind.Flag, string.Join(" · ", extras)));

        metaPanel.Children.Add(meta);

        var tagsPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        if (!string.IsNullOrWhiteSpace(ticket.WorkItemType)) tagsPanel.Children.Add(WorkspaceUi.Chip(ticket.WorkItemType));
        foreach (var tag in ticket.Tags.Take(8)) tagsPanel.Children.Add(WorkspaceUi.Chip(tag));
        if (tagsPanel.Children.Count > 0) metaPanel.Children.Add(tagsPanel);

        root.Children.Add(metaPanel);

        // ── 标签页 ──
        var tabs = new TKCode.Arc.Tabs
        {
            ContentMargin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 4, 0, 0),
        };
        tabs.Items.Add(new TKCode.Arc.TabItem
        {
            Header = t("TabDescription"),
            Content = BuildDescriptionTab(ticket, t),
        });
        tabs.Items.Add(new TKCode.Arc.TabItem
        {
            Header = string.Format(t("TabCommentsFmt"), ticket.Comments.Count),
            Content = BuildCommentsTab(ticket, t),
        });
        tabs.Items.Add(new TKCode.Arc.TabItem
        {
            Header = string.Format(t("TabLinkedEmailsFmt"), linkedEmails.Count),
            Content = BuildEmailsTab(linkedEmails, links, t, openUrl),
        });
        root.Children.Add(tabs);

        var scroll = new ScrollArea
        {
            Content = root,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        // 切换标签页回到顶部
        tabs.SelectionChanged += (_, _) => scroll.Offset = new Vector(0, 0);

        Content = scroll;
    }

    private static Control BuildDescriptionTab(DevopsTicket ticket, Func<string, string> t)
    {
        var stack = new StackPanel { Spacing = 12 };
        var hasContent = false;

        if (!string.IsNullOrWhiteSpace(ticket.Description))
        {
            stack.Children.Add(Section(t("SectionDescription"), ticket.Description));
            hasContent = true;
        }
        if (!string.IsNullOrWhiteSpace(ticket.ReproSteps))
        {
            stack.Children.Add(Section(t("SectionReproSteps"), ticket.ReproSteps));
            hasContent = true;
        }
        if (!string.IsNullOrWhiteSpace(ticket.AcceptanceCriteria))
        {
            stack.Children.Add(Section(t("SectionAcceptance"), ticket.AcceptanceCriteria));
            hasContent = true;
        }
        if (!string.IsNullOrWhiteSpace(ticket.History)
            && !string.Equals(ticket.History, ticket.Description, StringComparison.Ordinal))
        {
            stack.Children.Add(Section(t("SectionHistory"), ticket.History));
            hasContent = true;
        }

        if (!hasContent)
            stack.Children.Add(EmptyHint(LucideIconKind.FileText, t("TicketNoDescriptionTitle"), t("TicketNoDescriptionDesc")));

        stack.Margin = new Thickness(0, 0, 0, 6);
        return stack;
    }

    private static Control Section(string title, string text)
    {
        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(WorkspaceUi.Text(title, ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS, semibold: true));
        stack.Children.Add(new TKCode.Arc.Markdown
        {
            Text = text,
            LineHeight = 20,
            BlockSpacing = 8,
        });
        return stack;
    }

    private static Control BuildCommentsTab(DevopsTicket ticket, Func<string, string> t)
    {
        if (ticket.Comments.Count == 0)
            return EmptyHint(LucideIconKind.MessageSquare, t("TicketNoCommentsTitle"), t("TicketNoCommentsDesc"));

        var stack = new StackPanel { Spacing = 8 };
        foreach (var comment in ticket.Comments
                     .OrderByDescending(comment => comment.Date ?? DateTimeOffset.MinValue))
        {
            var author = string.IsNullOrWhiteSpace(comment.Author) ? "?" : comment.Author;
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 7 };
            header.Children.Add(new TKCode.Arc.Avatar
            {
                DisplayName = author,
                Size = AvatarSize.Small,
            });
            var name = WorkspaceUi.Text(author, ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeSM, semibold: true);
            Grid.SetColumn(name, 1);
            header.Children.Add(name);
            var date = WorkspaceUi.Text(WorkspaceUi.FormatTime(comment.Date), ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS);
            Grid.SetColumn(date, 2);
            header.Children.Add(date);

            var body = WorkspaceUi.SelectableText(comment.Text, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeSM);
            body.Margin = new Thickness(0, 7, 0, 0);

            var content = new StackPanel { Spacing = 0 };
            content.Children.Add(header);
            content.Children.Add(body);

            stack.Children.Add(WorkspaceUi.Panel(content, 10));
        }

        stack.Margin = new Thickness(0, 0, 0, 6);
        return stack;
    }

    private static Control BuildEmailsTab(
        IReadOnlyList<WorkspaceEmail> emails,
        IReadOnlyList<TicketEmailLink> links,
        Func<string, string> t,
        Func<string, Task> openUrl)
    {
        if (emails.Count == 0)
            return EmptyHint(LucideIconKind.Mail, t("TicketNoLinkedEmailsTitle"), t("TicketNoLinkedEmailsDesc"));

        var stack = new StackPanel { Spacing = 8 };
        foreach (var email in emails)
        {
            var link = links.FirstOrDefault(item =>
                string.Equals(item.EmailId, email.Id, StringComparison.OrdinalIgnoreCase));
            stack.Children.Add(BuildEmailCard(email, link, t, openUrl));
        }

        stack.Margin = new Thickness(0, 0, 0, 6);
        return stack;
    }

    private static Control BuildEmailCard(
        WorkspaceEmail email,
        TicketEmailLink? link,
        Func<string, string> t,
        Func<string, Task> openUrl)
    {
        var stack = new StackPanel { Spacing = 5 };

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
        var badge = WorkspaceUi.MakeBadge(
            string.IsNullOrWhiteSpace(email.Category) ? t("BadgeEmail") : email.Category,
            WorkspaceUi.CategoryTone(email.Category));
        Grid.SetColumn(badge, 0);
        top.Children.Add(badge);
        var subject = WorkspaceUi.Text(email.Subject, ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeSM, semibold: true, wrap: true);
        Grid.SetColumn(subject, 1);
        top.Children.Add(subject);
        var date = WorkspaceUi.Text(WorkspaceUi.FormatTime(email.Date), ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS);
        date.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(date, 2);
        top.Children.Add(date);
        stack.Children.Add(top);

        var from = WorkspaceEntryCard.DisplayName(email.From);
        if (from.Length > 0)
            stack.Children.Add(WorkspaceUi.Text(string.Format(t("FromFmt"), from), ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS));

        var summary = !string.IsNullOrWhiteSpace(email.SummaryText)
            ? email.SummaryText
            : email.OneLine;
        if (!string.IsNullOrWhiteSpace(summary))
        {
            var summaryBlock = WorkspaceUi.Text(summary, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeSM, wrap: true);
            summaryBlock.MaxLines = 3;
            stack.Children.Add(summaryBlock);
        }

        if (!string.IsNullOrWhiteSpace(email.Action))
            stack.Children.Add(WorkspaceUi.Text(t("ActionPrefix") + email.Action, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS, wrap: true));

        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var evidence = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (link is not null)
        {
            evidence.Children.Add(WorkspaceUi.MakeBadge(LinkMethodLabel(link.Method, t), MethodTone(link.Method)));
            evidence.Children.Add(WorkspaceUi.Text(
                string.Format(t("LinkConfidenceFmt"), (int)Math.Round(link.Confidence * 100)),
                ArcDesignTokenKind.TextMuted,
                ArcDesignTokenKind.TypeXS));
            if (!string.IsNullOrWhiteSpace(link.Reason))
                evidence.Children.Add(WorkspaceUi.Text("· " + link.Reason, ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS));
        }

        var open = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 24,
            MinHeight = 0,
            Padding = new Thickness(6, 0, 6, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    WorkspaceUi.Icon(LucideIconKind.ExternalLink, 11, ArcDesignTokenKind.Accent),
                    WorkspaceUi.Text(t("OpenEmail"), ArcDesignTokenKind.Accent, ArcDesignTokenKind.TypeXS),
                },
            },
        };
        open.Click += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(email.Link)) await openUrl(email.Link);
        };

        Grid.SetColumn(evidence, 0);
        Grid.SetColumn(open, 1);
        footer.Children.Add(evidence);
        footer.Children.Add(open);
        footer.Margin = new Thickness(0, 3, 0, 0);
        stack.Children.Add(footer);

        return WorkspaceUi.Panel(stack, 10);
    }

    public static string LinkMethodLabel(string? method, Func<string, string> t) => (method ?? "").ToLowerInvariant() switch
    {
        "explicit" => t("LinkMethodExplicit"),
        "ai" => t("LinkMethodAi"),
        _ => t("LinkMethodKeyword"),
    };

    public static BadgeTone MethodTone(string? method) => (method ?? "").ToLowerInvariant() switch
    {
        "explicit" => BadgeTone.Success,
        "ai" => BadgeTone.Info,
        _ => BadgeTone.Neutral,
    };

    private static Control EmptyHint(LucideIconKind icon, string title, string description)
    {
        var stack = new StackPanel
        {
            Spacing = 7,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 26, 0, 26),
            MaxWidth = 360,
        };
        var iconControl = WorkspaceUi.Icon(icon, 30, ArcDesignTokenKind.TextMuted);
        iconControl.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(iconControl);
        var titleBlock = WorkspaceUi.Text(title, ArcDesignTokenKind.Foreground, ArcDesignTokenKind.TypeBase, semibold: true, wrap: true);
        titleBlock.TextAlignment = TextAlignment.Center;
        titleBlock.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(titleBlock);
        var descBlock = WorkspaceUi.Text(description, ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeSM, wrap: true);
        descBlock.TextAlignment = TextAlignment.Center;
        descBlock.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(descBlock);
        return stack;
    }
}
