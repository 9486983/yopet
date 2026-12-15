using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using TodoPlugin.Core;
using TodoPlugin.Workspace;

namespace TodoPlugin.Views;

/// <summary>左侧列表卡片：一张票据（带关联邮件数）或一封尚未关联票据的独立邮件。</summary>
public sealed class WorkspaceEntryCard : UserControl
{
    public WorkspaceEntryCard(
        WorkspaceEntry entry,
        Func<string, string> localize,
        bool selected,
        Action<string> onSelect,
        bool isChecked = false,
        Action<string, bool>? onCheckedChanged = null)
    {
        var t = localize ?? throw new ArgumentNullException(nameof(localize));

        var accent = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 1, 0, 1),
        };
        ArcTokens.Bind(accent, Border.BackgroundProperty, entry.IsTicket ? StateAccent(entry) : AccentColor(entry));

        var content = new StackPanel { Spacing = 5 };

        // 顶部：勾选框（用于汇报邮件）/ 类型 / 编号 / 状态 + 时间
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var checkbox = new TKCode.Arc.Checkbox
        {
            IsChecked = isChecked,
            Content = null,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };
        ToolTip.SetTip(checkbox, t("SelectForReport"));
        checkbox.IsCheckedChanged += (_, _) => onCheckedChanged?.Invoke(entry.Key, checkbox.IsChecked == true);
        checkbox.PointerPressed += (_, e) => e.Handled = true;
        Grid.SetColumn(checkbox, 0);
        top.Children.Add(checkbox);

        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (entry.Ticket is { } ticket)
        {
            if (!string.IsNullOrWhiteSpace(ticket.WorkItemType))
                badges.Children.Add(WorkspaceUi.MakeBadge(ticket.WorkItemType, WorkspaceUi.TypeTone(ticket.WorkItemType)));
            badges.Children.Add(WorkspaceUi.Text("#" + ticket.Id, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS, semibold: true));
            if (!string.IsNullOrWhiteSpace(ticket.State))
                badges.Children.Add(WorkspaceUi.MakeBadge(ticket.State, WorkspaceUi.StateTone(ticket.State)));
        }
        else if (entry.Email is { } email)
        {
            badges.Children.Add(WorkspaceUi.Icon(LucideIconKind.Mail, 12, ArcDesignTokenKind.Accent));
            if (!string.IsNullOrWhiteSpace(email.Category))
                badges.Children.Add(WorkspaceUi.MakeBadge(email.Category, WorkspaceUi.CategoryTone(email.Category)));
            if (email.Focus)
                badges.Children.Add(WorkspaceUi.MakeBadge(t("BadgeFocus"), BadgeTone.Info));
        }

        var time = WorkspaceUi.Text(WorkspaceUi.FormatTime(entry.ActivityAt), ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS);
        time.HorizontalAlignment = HorizontalAlignment.Right;
        time.Margin = new Thickness(6, 0, 0, 0);

        Grid.SetColumn(badges, 1);
        Grid.SetColumn(time, 2);
        top.Children.Add(badges);
        top.Children.Add(time);
        content.Children.Add(top);

        // 标题（最多两行）
        var title = WorkspaceUi.Text(
            entry.Title,
            entry.IsClosed ? ArcDesignTokenKind.TextMuted : ArcDesignTokenKind.Foreground,
            ArcDesignTokenKind.TypeBase,
            semibold: !entry.IsClosed,
            wrap: true);
        title.MaxLines = 2;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        content.Children.Add(title);

        // 底部：负责人 / 发件人 + 关联邮件 / 标签
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (entry.Ticket is { } owner)
        {
            var name = string.IsNullOrWhiteSpace(owner.AssignedTo) ? t("Unassigned") : owner.AssignedTo;
            left.Children.Add(new TKCode.Arc.Avatar
            {
                DisplayName = name,
                Size = AvatarSize.Small,
            });
            left.Children.Add(WorkspaceUi.Text(name, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS));

            if (entry.LinkedEmails.Count > 0)
            {
                var pill = new Border
                {
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(4, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 3,
                        Children =
                        {
                            WorkspaceUi.Icon(LucideIconKind.Mail, 10, ArcDesignTokenKind.Accent),
                            WorkspaceUi.Text(
                                string.Format(t("LinkedCountFmt"), entry.LinkedEmails.Count),
                                ArcDesignTokenKind.Accent,
                                ArcDesignTokenKind.TypeXS),
                        },
                    },
                };
                ArcTokens.Bind(pill, Border.BackgroundProperty, ArcDesignTokenKind.AccentSubtle);
                pill.BindCornerRadius(ArcDesignTokenKind.RadiusPill);
                left.Children.Add(pill);
            }
        }
        else if (entry.Email is { } mail)
        {
            var name = DisplayName(mail.From);
            left.Children.Add(new TKCode.Arc.Avatar
            {
                DisplayName = name,
                Size = AvatarSize.Small,
            });
            left.Children.Add(WorkspaceUi.Text(name, ArcDesignTokenKind.TextSecondary, ArcDesignTokenKind.TypeXS));
        }

        var tagsText = entry.Ticket is { } ticketItem && ticketItem.Tags.Count > 0
            ? string.Join(" · ", ticketItem.Tags.Take(2))
            : "";
        if (tagsText.Length > 0)
        {
            var tags = WorkspaceUi.Text(tagsText, ArcDesignTokenKind.TextMuted, ArcDesignTokenKind.TypeXS);
            tags.HorizontalAlignment = HorizontalAlignment.Right;
            tags.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(tags, 1);
            bottom.Children.Add(tags);
        }

        Grid.SetColumn(left, 0);
        bottom.Children.Add(left);
        content.Children.Add(bottom);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 9,
        };
        Grid.SetColumn(accent, 0);
        Grid.SetColumn(content, 1);
        grid.Children.Add(accent);
        grid.Children.Add(content);

        var surface = new Border
        {
            Padding = new Thickness(10, 9, 10, 9),
            BorderThickness = new Thickness(selected ? 1.5 : 1),
            Child = grid,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ArcTokens.Bind(surface, Border.BackgroundProperty,
            selected ? ArcDesignTokenKind.SurfaceRaised : ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(surface, Border.BorderBrushProperty,
            selected ? ArcDesignTokenKind.Accent : ArcDesignTokenKind.BorderSubtle);
        surface.BindCornerRadius(ArcDesignTokenKind.RadiusControl);

        surface.PointerPressed += (_, e) =>
        {
            onSelect(entry.Key);
            e.Handled = true;
        };

        // 悬停时描边加深，提示可点击
        surface.PointerEntered += (_, _) =>
        {
            if (!selected) ArcTokens.Bind(surface, Border.BorderBrushProperty, ArcDesignTokenKind.BorderStrong);
        };
        surface.PointerExited += (_, _) =>
        {
            if (!selected) ArcTokens.Bind(surface, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        };

        Content = surface;
    }

    private static ArcDesignTokenKind StateAccent(WorkspaceEntry entry)
    {
        var state = entry.Ticket?.State ?? "";
        if (entry.IsClosed) return ArcDesignTokenKind.TextMuted;
        if (state.Equals("Failed", StringComparison.OrdinalIgnoreCase)) return ArcDesignTokenKind.Danger;
        if (state.Equals("Retest", StringComparison.OrdinalIgnoreCase)) return ArcDesignTokenKind.Warning;
        if (state.Equals("Resolved", StringComparison.OrdinalIgnoreCase) || state.Equals("Fixed", StringComparison.OrdinalIgnoreCase))
            return ArcDesignTokenKind.Success;
        return ArcDesignTokenKind.Accent;
    }

    private static ArcDesignTokenKind AccentColor(WorkspaceEntry entry) => ArcDesignTokenKind.Accent;

    public static string DisplayName(string? from)
    {
        var value = (from ?? "").Trim();
        if (value.Length == 0) return "";
        var index = value.IndexOf('<');
        if (index > 0) value = value[..index].Trim();
        return value.Length == 0 ? from!.Trim() : value;
    }
}
