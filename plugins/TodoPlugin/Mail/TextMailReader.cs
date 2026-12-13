using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TodoPlugin.Mail;

/// <summary>
/// 读取已经导出成 Markdown / 纯文本的单封邮件。
/// 兼容「邮件转 Markdown」插件的输出格式（<c># 主题</c> + <c>- **From**: ...</c>），
/// 也兼容手写的 <c>From:</c> / <c>发件人：</c>。
/// </summary>
public static class TextMailReader
{
    private static readonly Regex Metadata = new(
        @"^\s*(?:-\s*)?(?:\*\*)?(?<label>From|To|Cc|Date|Sent|发件人|收件人|抄送|日期|时间)(?:\*\*)?\s*[:：]\s*(?<value>.+?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OutlookLink = new(
        @"https?://outlook\.(?:cloud\.microsoft|office\.com|office365\.com|live\.com)/mail/[^\s""'<>)\]]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DateInFileName = new(
        @"(?<date>\d{4}-\d{2}-\d{2})",
        RegexOptions.Compiled);

    public static MailItem? Read(string path, DateTimeOffset fallbackDate)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(text)) return null;

        var lines = text.Replace("\r\n", "\n").Split('\n');

        var subject = "";
        var from = "";
        var to = "";
        var cc = "";
        DateTimeOffset? date = null;

        var index = 0;
        while (index < lines.Length && string.IsNullOrWhiteSpace(lines[index])) index++;

        if (index < lines.Length && lines[index].StartsWith("# ", StringComparison.Ordinal))
        {
            subject = lines[index][2..].Trim();
            index++;
        }

        var bodyStart = index;
        for (; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0)
            {
                bodyStart = index + 1;
                continue;
            }

            var match = Metadata.Match(line);
            if (!match.Success) break;

            var value = match.Groups["value"].Value.Trim();
            switch (match.Groups["label"].Value.ToLowerInvariant())
            {
                case "from" or "发件人":
                    from = value;
                    break;
                case "to" or "收件人":
                    to = value;
                    break;
                case "cc" or "抄送":
                    cc = value;
                    break;
                case "date" or "sent" or "日期" or "时间":
                    date = ParseDate(value);
                    break;
            }

            bodyStart = index + 1;
        }

        var body = string.Join("\n", lines[bodyStart..]).Trim();
        if (subject.Length == 0) subject = Path.GetFileNameWithoutExtension(path);
        if (from.Length == 0) from = "未知发件人";
        date ??= ParseFileNameDate(path) ?? fallbackDate;

        var linkMatch = OutlookLink.Match(body);
        var url = linkMatch.Success ? linkMatch.Value.TrimEnd('.', ',', ';') : null;

        return new MailItem
        {
            Id = MailItem.CreateId(null, subject, from, date),
            Subject = subject,
            From = from,
            To = to,
            Cc = cc,
            Date = date,
            Body = body,
            SourcePath = path,
            Url = url,
        };
    }

    private static DateTimeOffset? ParseDate(string value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal,
            out var date)
            ? date
            : null;

    private static DateTimeOffset? ParseFileNameDate(string path)
    {
        var match = DateInFileName.Match(Path.GetFileNameWithoutExtension(path));
        return match.Success && DateTime.TryParseExact(
            match.Groups["date"].Value,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out var date)
            ? new DateTimeOffset(date)
            : null;
    }
}
