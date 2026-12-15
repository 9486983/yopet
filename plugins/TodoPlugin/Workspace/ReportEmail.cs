using System.Net;
using System.Text;

namespace TodoPlugin.Workspace;

/// <summary>一封待发送的处理汇报邮件（收件人 + 主题 + 用户正文 + 自动附上的处理明细）。</summary>
public sealed class ReportEmail
{
    public List<string> To { get; init; } = new();

    public List<string> Cc { get; init; } = new();

    public string Subject { get; init; } = "";

    public string UserBody { get; init; } = "";

    public string PlainBody { get; init; } = "";

    public string HtmlBody { get; init; } = "";

    public IReadOnlyList<WorkspaceEntry> Entries { get; init; } = Array.Empty<WorkspaceEntry>();
}

public sealed record SendMailResult(bool Sent, bool DraftOpened, string Message)
{
    public static SendMailResult Ok(string message) => new(true, false, message);

    public static SendMailResult Draft(string message) => new(false, true, message);

    public static SendMailResult Failed(string message) => new(false, false, message);
}

/// <summary>把勾选的票据 / 邮件 + 用户输入的正文组装成汇报邮件。</summary>
public static class ReportEmailBuilder
{
    public static string DefaultSubject(DateTimeOffset now) =>
        "PLM 票据处理进展汇报 - " + now.ToLocalTime().ToString("yyyy-MM-dd");

    /// <summary>解析收件人：支持 ; , 、 空格 换行分隔，只保留含 @ 的地址并去重。</summary>
    public static List<string> ParseAddresses(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new List<string>();

        return raw
            .Split(new[] { ';', ',', '，', '；', '、', '\n', '\r', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(address => address.Trim().Trim('<', '>'))
            .Where(address => address.Length > 3 && address.Contains('@'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>从所选条目推断同事邮箱：票据负责人 + 邮件发件人，排除本人。</summary>
    public static List<string> SuggestRecipients(IEnumerable<WorkspaceEntry> entries, string? myEmail)
    {
        var self = (myEmail ?? "").Trim();
        var addresses = new List<string>();

        void Add(string? address)
        {
            var value = (address ?? "").Trim();
            if (value.Length == 0 || !value.Contains('@')) return;
            if (self.Length > 0 && value.Equals(self, StringComparison.OrdinalIgnoreCase)) return;
            if (!addresses.Any(existing => existing.Equals(value, StringComparison.OrdinalIgnoreCase)))
                addresses.Add(value);
        }

        foreach (var entry in entries)
        {
            if (entry.Ticket is { } ticket) Add(ticket.AssignedEmail);
            if (entry.Email is { } email) Add(email.FromAddress);
        }

        return addresses;
    }

    public static ReportEmail Build(
        IReadOnlyList<WorkspaceEntry> entries,
        string? toRaw,
        string? ccRaw,
        string? subject,
        string? body,
        DateTimeOffset now)
    {
        var to = ParseAddresses(toRaw);
        var cc = ParseAddresses(ccRaw);
        var subjectText = (subject ?? "").Trim();
        if (subjectText.Length == 0) subjectText = DefaultSubject(now);
        if (subjectText.Length > 200) subjectText = subjectText[..200];

        var userBody = (body ?? "").Replace("\r\n", "\n").Trim();
        var plain = new StringBuilder();
        if (userBody.Length > 0)
        {
            plain.Append(userBody);
            plain.Append("\n\n");
        }

        plain.Append("处理明细（").Append(entries.Count).Append(" 项）：\n");
        for (var i = 0; i < entries.Count; i++)
            plain.Append(FormatPlainItem(entries[i], i + 1)).Append('\n');

        var html = new StringBuilder();
        if (userBody.Length > 0)
        {
            foreach (var paragraph in userBody.Split('\n'))
            {
                html.Append("<p style=\"margin:0 0 8px 0\">")
                    .Append(WebUtility.HtmlEncode(paragraph).Replace("  ", "&nbsp;&nbsp;"))
                    .Append("</p>");
            }
        }

        html.Append("<p style=\"margin:12px 0 6px 0\"><b>处理明细（").Append(entries.Count).Append(" 项）</b></p>");
        html.Append("<ol style=\"margin:0;padding-left:20px\">");
        foreach (var entry in entries)
            html.Append("<li style=\"margin:0 0 6px 0\">").Append(FormatHtmlItem(entry)).Append("</li>");
        html.Append("</ol>");

        return new ReportEmail
        {
            To = to,
            Cc = cc,
            Subject = subjectText,
            UserBody = userBody,
            PlainBody = plain.ToString().TrimEnd(),
            HtmlBody = html.ToString(),
            Entries = entries,
        };
    }

    private static string FormatPlainItem(WorkspaceEntry entry, int index)
    {
        if (entry.Ticket is { } ticket)
        {
            var line = new StringBuilder();
            line.Append(index).Append(". #").Append(ticket.Id);
            if (!string.IsNullOrWhiteSpace(ticket.WorkItemType)) line.Append(" [").Append(ticket.WorkItemType).Append(']');
            if (!string.IsNullOrWhiteSpace(ticket.State)) line.Append(" [").Append(ticket.State).Append(']');
            line.Append(' ').Append(ticket.Title.Trim());
            if (!string.IsNullOrWhiteSpace(ticket.AssignedTo)) line.Append(" — 负责人：").Append(ticket.AssignedTo);
            if (!string.IsNullOrWhiteSpace(ticket.Url)) line.Append('\n').Append("   ").Append(ticket.Url);
            return line.ToString();
        }

        if (entry.Email is { } email)
        {
            var line = new StringBuilder();
            line.Append(index).Append(". [邮件] ").Append(email.Subject.Trim());
            var from = Views.WorkspaceEntryCard.DisplayName(email.From);
            if (from.Length > 0) line.Append(" — 发件人：").Append(from);
            if (!string.IsNullOrWhiteSpace(email.Link)) line.Append('\n').Append("   ").Append(email.Link);
            return line.ToString();
        }

        return index + ". " + entry.Title;
    }

    private static string FormatHtmlItem(WorkspaceEntry entry)
    {
        if (entry.Ticket is { } ticket)
        {
            var sb = new StringBuilder();
            sb.Append("<b>#").Append(ticket.Id).Append("</b>");
            var meta = new List<string>();
            if (!string.IsNullOrWhiteSpace(ticket.WorkItemType)) meta.Add(ticket.WorkItemType);
            if (!string.IsNullOrWhiteSpace(ticket.State)) meta.Add(ticket.State);
            if (meta.Count > 0) sb.Append(" [").Append(WebUtility.HtmlEncode(string.Join(" · ", meta))).Append(']');
            sb.Append(' ');
            if (!string.IsNullOrWhiteSpace(ticket.Url))
                sb.Append("<a href=\"").Append(WebUtility.HtmlEncode(ticket.Url)).Append("\">")
                    .Append(WebUtility.HtmlEncode(ticket.Title)).Append("</a>");
            else
                sb.Append(WebUtility.HtmlEncode(ticket.Title));
            if (!string.IsNullOrWhiteSpace(ticket.AssignedTo))
                sb.Append(" — 负责人：").Append(WebUtility.HtmlEncode(ticket.AssignedTo));
            return sb.ToString();
        }

        if (entry.Email is { } email)
        {
            var sb = new StringBuilder();
            sb.Append("<b>[邮件]</b> ");
            if (!string.IsNullOrWhiteSpace(email.Link))
                sb.Append("<a href=\"").Append(WebUtility.HtmlEncode(email.Link)).Append("\">")
                    .Append(WebUtility.HtmlEncode(email.Subject)).Append("</a>");
            else
                sb.Append(WebUtility.HtmlEncode(email.Subject));
            var from = Views.WorkspaceEntryCard.DisplayName(email.From);
            if (from.Length > 0) sb.Append(" — 发件人：").Append(WebUtility.HtmlEncode(from));
            return sb.ToString();
        }

        return WebUtility.HtmlEncode(entry.Title);
    }
}
