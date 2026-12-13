namespace TodoPlugin.Outlook;

/// <summary>Outlook Web 读取通道（Alma 内置浏览器 / Edge CDP …）。</summary>
public interface IOutlookReader
{
    Task<OutlookReadResult> ReadAsync(DateTimeOffset now, int maxMails, CancellationToken cancellationToken);
}
