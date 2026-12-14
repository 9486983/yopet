namespace TodoPlugin.Outlook;

/// <summary>Outlook Web 读取通道（Alma 内置浏览器 / Edge CDP …）。</summary>
public interface IOutlookReader
{
    Task<OutlookReadResult> ReadAsync(DateTimeOffset now, int maxMails, CancellationToken cancellationToken);
}

/// <summary>能进一步打开邮件阅读窗格、读取完整正文的通道。</summary>
public interface IOutlookBodyReader
{
    Task<string?> ReadBodyAsync(TodoPlugin.Mail.MailItem mail, CancellationToken cancellationToken);
}
