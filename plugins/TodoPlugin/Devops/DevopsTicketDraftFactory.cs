using TodoPlugin.Core;

namespace TodoPlugin.Devops;

/// <summary>把 Azure DevOps 工作项转成统一的待办草稿（走同一个 TodoStore 入口）。</summary>
public static class DevopsTicketDraftFactory
{
    public static string SourceKey(DevopsTicket ticket) =>
        "devops:" + ticket.Org + "/" + ticket.Project + ":" + ticket.Id;

    public static TodoDraft FromTicket(DevopsTicket ticket) => new()
    {
        Title = BuildTitle(ticket),
        Description = BuildDescription(ticket),
        Status = MapStatus(ticket.State),
        Source = "devops",
        SourceKey = SourceKey(ticket),
        SourceRef = ticket.Url,
        DueAt = ticket.DueAt?.ToLocalTime().ToString("yyyy-MM-dd"),
        ReceivedAt = ticket.ChangedAt ?? ticket.CreatedAt,
        Priority = MapPriority(ticket),
        Tags = BuildTags(ticket),
        Category = ticket.WorkItemType,
        Focus = MapPriority(ticket) == TodoPriority.High && !ticket.IsClosed,
        Engine = "azure-devops",
    };

    public static string BuildTitle(DevopsTicket ticket)
    {
        var title = "#" + ticket.Id + " " + (ticket.Title ?? "").Trim();
        return title.Length <= 110 ? title : title[..110] + "…";
    }

    public static string MapStatus(string? state)
    {
        if (DevopsTicket.IsClosedState(state))
        {
            return string.Equals(state, "Removed", StringComparison.OrdinalIgnoreCase)
                ? TodoStatus.Cancelled
                : TodoStatus.Done;
        }

        return DevopsTicket.IsDoingState(state) ? TodoStatus.Doing : TodoStatus.Open;
    }

    public static string MapPriority(DevopsTicket ticket)
    {
        if (ticket.Priority is 1) return TodoPriority.High;
        if (ticket.Priority is 4) return TodoPriority.Low;
        if (ticket.Priority is 3) return TodoPriority.Low;
        if (!string.IsNullOrWhiteSpace(ticket.Severity)
            && ticket.Severity.TrimStart().StartsWith("1", StringComparison.Ordinal))
            return TodoPriority.High;
        return TodoPriority.Normal;
    }

    private static List<string> BuildTags(DevopsTicket ticket)
    {
        var tags = new List<string>();
        if (!string.IsNullOrWhiteSpace(ticket.WorkItemType)) tags.Add(ticket.WorkItemType);
        tags.AddRange(ticket.Tags);
        return tags
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();
    }

    private static string BuildDescription(DevopsTicket ticket)
    {
        var lines = new List<string>();

        var head = new List<string>();
        if (!string.IsNullOrWhiteSpace(ticket.WorkItemType)) head.Add(ticket.WorkItemType);
        if (!string.IsNullOrWhiteSpace(ticket.State)) head.Add("状态：" + ticket.State);
        if (!string.IsNullOrWhiteSpace(ticket.AssignedTo)) head.Add("负责人：" + ticket.AssignedTo);
        if (head.Count > 0) lines.Add(string.Join(" · ", head));

        var meta = new List<string>();
        if (ticket.Priority is { } priority) meta.Add("优先级 " + priority);
        if (!string.IsNullOrWhiteSpace(ticket.Severity)) meta.Add("严重性 " + ticket.Severity);
        if (!string.IsNullOrWhiteSpace(ticket.AreaPath)) meta.Add(ticket.AreaPath);
        if (meta.Count > 0) lines.Add(string.Join(" · ", meta));

        AppendBlock(lines, ticket.Description);
        if (!string.IsNullOrWhiteSpace(ticket.ReproSteps)) AppendBlock(lines, "重现步骤：\n" + ticket.ReproSteps);
        if (!string.IsNullOrWhiteSpace(ticket.AcceptanceCriteria)) AppendBlock(lines, "验收标准：\n" + ticket.AcceptanceCriteria);

        var latestComment = ticket.Comments
            .OrderByDescending(comment => comment.Date ?? DateTimeOffset.MinValue)
            .FirstOrDefault();
        if (latestComment is not null && !string.IsNullOrWhiteSpace(latestComment.Text))
            AppendBlock(lines, "最新评论（" + latestComment.Author + "）：\n" + latestComment.Text);

        return string.Join("\n\n", lines);
    }

    private static void AppendBlock(List<string> lines, string text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0) return;
        if (value.Length > 1200) value = value[..1200].TrimEnd() + "…";
        lines.Add(value);
    }
}
