using TodoPlugin.Core;
using TodoPlugin.Summarization;

namespace TodoPlugin.Sources;

/// <summary>把统一汇总结果转成待办草稿（决定哪些邮件值得进入待办清单）。</summary>
public static class TodoDraftFactory
{
    public static TodoDraft? FromSummary(MailSummary summary)
    {
        // 只有「待办」分类或明确需要本人行动才进入清单；
        // 「重点关注」是标记，不是待办，FYI 不因为 focus=true 就变成待办。
        var needsAction = summary.Category == SummaryVocabulary.Todo
                          || summary.NeedMe == SummaryVocabulary.Yes;

        if (!needsAction) return null;

        // 已经闭环 / 已解决，且没有明确要求本人行动的，不再生成新待办
        if (SummaryVocabulary.IsClosedStatus(summary.Status)
            && summary.NeedMe != SummaryVocabulary.Yes)
            return null;

        var title = summary.TodoTitle.Trim();
        if (title.Length == 0) title = summary.Mail.Subject;
        if (title.Length > 80) title = title[..80];

        var tags = summary.Tags
            .Concat(summary.Category == SummaryVocabulary.Fyi ? Array.Empty<string>() : new[] { summary.Category })
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToList();

        return new TodoDraft
        {
            Title = title,
            Description = BuildDescription(summary),
            Source = "email",
            IsReply = summary.Mail.IsReply,
            SourceKey = "email:" + summary.Mail.Id,
            SourceRef = summary.Mail.Link,
            DueAt = summary.DueDate,
            ReceivedAt = summary.Mail.Date,
            Priority = summary.Focus ? TodoPriority.High : TodoPriority.Normal,
            Tags = tags,
            Category = summary.Category,
            Focus = summary.Focus,
            Engine = summary.Engine,
        };
    }

    public static TodoDraft Manual(string title, string description, string priority, string? dueAt, IEnumerable<string> tags) =>
        new()
        {
            Title = title.Trim(),
            Description = description.Trim(),
            Source = "manual",
            SourceKey = "manual:" + Guid.NewGuid().ToString("N")[..8],
            Priority = TodoPriority.Normalize(priority),
            DueAt = dueAt,
            Tags = tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Take(6).ToList(),
            Engine = "manual",
        };

    private static string BuildDescription(MailSummary summary)
    {
        var lines = new List<string>();

        if (!string.IsNullOrWhiteSpace(summary.Summary))
            lines.Add(summary.Summary.Trim());

        if (!string.IsNullOrWhiteSpace(summary.Action))
            lines.Add("需要做什么：" + summary.Action.Trim());

        var status = summary.Status;
        if (!string.IsNullOrWhiteSpace(summary.StatusNote))
            status += "（" + summary.StatusNote.Trim() + "）";
        if (!string.IsNullOrWhiteSpace(status))
            lines.Add("状态：" + status);

        lines.Add($"来源：{summary.Mail.From} · {summary.Mail.DisplayDate} · {summary.Category}");

        return string.Join("\n\n", lines);
    }
}
