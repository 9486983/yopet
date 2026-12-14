using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TodoPlugin.Mail;

/// <summary>
/// 一封（或一个会话里最新的一封）邮件 —— 日报的最小输入单元。
/// </summary>
public sealed class MailItem
{
    private static readonly Regex SubjectPrefix = new(
        @"^\s*(?:(?:回复|答复|转发|轉發|回覆|re|fw|fwd|aw|wg)\s*[:：]\s*)+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AddressInBrackets = new(
        @"<([^<>@\s]+@[^<>\s]+)>",
        RegexOptions.Compiled);

    public required string Id { get; init; }

    public required string Subject { get; init; }

    public string From { get; init; } = "";

    public string To { get; init; } = "";

    public string Cc { get; init; } = "";

    public DateTimeOffset? Date { get; init; }

    public string Body { get; set; } = "";

    public string SourcePath { get; init; } = "";

    /// <summary>邮件正文里的 Outlook 深链（如果有）。</summary>
    public string? Url { get; init; }

    public int AttachmentCount { get; init; }

    /// <summary>同一主题合并了多少封邮件（0/1 表示未合并）。</summary>
    public int ThreadCount { get; set; } = 1;

    public string NormalizedSubject => NormalizeSubject(Subject);

    /// <summary>主题是回复（Re: / 回复: / 答复: 等），说明是同一会话里的后续消息。</summary>
    public bool IsReply => Regex.IsMatch(
        Subject ?? "",
        @"^\s*(?:(?:re|回复|答复|回覆|aw|wg)\s*[:：])",
        RegexOptions.IgnoreCase);

    /// <summary>Outlook 列表行本身标记为会议邀请；不依赖 AI 的分类结果。</summary>
    public bool IsMeeting { get; init; }

    /// <summary>用于合并同一会话的键：主题 + 发件人地址。</summary>
    public string ThreadKey => NormalizedSubject + "|" + FromAddress;

    public string FromAddress
    {
        get
        {
            var match = AddressInBrackets.Match(From ?? "");
            return match.Success ? match.Groups[1].Value.ToLowerInvariant() : (From ?? "").Trim().ToLowerInvariant();
        }
    }

    public string DisplayDate => Date?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "时间未知";

    /// <summary>优先使用 Outlook 深链，其次退回本地源文件链接。</summary>
    public string Link => !string.IsNullOrWhiteSpace(Url)
        ? Url
        : (string.IsNullOrWhiteSpace(SourcePath)
            ? ""
            : new Uri(SourcePath).AbsoluteUri);

    public static string NormalizeSubject(string? subject)
    {
        var value = (subject ?? "").Trim();
        if (value.Length == 0) return "(无主题)";

        // 有些系统会叠加多层前缀，循环剥掉
        for (var i = 0; i < 4; i++)
        {
            var next = SubjectPrefix.Replace(value, "");
            if (next == value) break;
            value = next;
        }

        value = Regex.Replace(value, @"\s+", " ").Trim();
        return value.Length == 0 ? "(无主题)" : value;
    }

    /// <summary>稳定 Id：优先 Message-ID，其次主题 + 发件人 + 时间。</summary>
    public static string CreateId(string? messageId, string? subject, string? from, DateTimeOffset? date)
    {
        var key = !string.IsNullOrWhiteSpace(messageId)
            ? messageId.Trim()
            : $"{NormalizeSubject(subject)}|{from}|{date?.ToUniversalTime().ToString("O")}";

        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash)[..12];
    }
}
