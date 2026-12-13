using TodoPlugin.Mail;

namespace TodoPlugin.Outlook;

/// <summary>一次 Outlook Web 读取的结果。</summary>
public sealed class OutlookReadResult
{
    public bool Available { get; init; }

    public string AccountName { get; init; } = "";

    public IReadOnlyList<MailItem> Mails { get; init; } = Array.Empty<MailItem>();

    /// <summary>已发送文件夹里的主题，用于判断是否已回复。</summary>
    public IReadOnlyList<string> SentSubjects { get; init; } = Array.Empty<string>();

    public string? Error { get; init; }

    public static OutlookReadResult Unavailable(string error) => new() { Available = false, Error = error };
}
