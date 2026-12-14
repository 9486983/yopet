using TodoPlugin.Mail;
using TodoPlugin.Outlook;
using TodoPlugin.Summarization;

namespace TodoPlugin.Sources;

/// <summary>
/// 唯一邮件来源：已登录的 Outlook Web（收件箱 + 已发送）。
/// 优先复用 Alma 内置浏览器；没有 Alma 时使用 Edge 独立配置目录。
/// 不做本地文件兜底；浏览器不可用时明确报错。
/// </summary>
public sealed class OutlookWebTodoSource : ITodoSource
{
    public string Id => "outlook-web";

    public string Name => "Outlook 网页";

    public async Task<TodoSourceResult> CollectAsync(TodoSourceContext context, CancellationToken cancellationToken)
    {
        var result = new TodoSourceResult();

        OutlookReadResult? last = null;
        var readers = new IOutlookReader[]
        {
            new AlmaIabOutlookReader(),
            new EdgeCdpOutlookReader(),
        };

        foreach (var reader in readers)
        {
            try
            {
                var snapshot = await reader.ReadAsync(context.Now, context.Options.MaxMails, cancellationToken);
                if (snapshot.Available)
                {
                    await EnrichBodiesAsync(reader, snapshot.Mails, context, result, cancellationToken);
                    return await BuildAsync(snapshot, context, result, cancellationToken);
                }

                last = snapshot;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = OutlookReadResult.Unavailable(ex.Message);
            }
        }

        result.Unavailable = true;
        result.Note = last?.Error ?? "Outlook Web 当前不可用";
        return result;
    }

    private static async Task EnrichBodiesAsync(
        IOutlookReader reader,
        IReadOnlyList<MailItem> mails,
        TodoSourceContext context,
        TodoSourceResult result,
        CancellationToken cancellationToken)
    {
        if (reader is not IOutlookBodyReader bodyReader) return;

        // 列表行只有预览；没有预览的邮件打开阅读窗格读完整会话，
        // 这样 AI 能看到最新回复到底在找谁，而不是只看 “pending your action”。
        var candidates = mails
            .Where(mail => mail.Body.Contains("No preview is available", StringComparison.OrdinalIgnoreCase))
            .Take(6)
            .ToList();

        foreach (var mail in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var body = await bodyReader.ReadBodyAsync(mail, cancellationToken);
                if (!string.IsNullOrWhiteSpace(body))
                    mail.Body = body;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Warn($"「{mail.Subject}」读取正文失败（{ex.Message}），继续使用列表预览");
            }
        }
    }

    private static async Task<TodoSourceResult> BuildAsync(
        OutlookReadResult snapshot,
        TodoSourceContext context,
        TodoSourceResult result,
        CancellationToken cancellationToken)
    {
        result.ScannedMails = snapshot.Mails.Count;
        if (snapshot.Mails.Count == 0)
        {
            result.Note = "Outlook Web 没有新邮件";
            return result;
        }

        await MailBatchSummarizer.RunAsync(
            snapshot.Mails,
            context,
            result,
            snapshot.AccountName,
            snapshot.SentSubjects,
            cancellationToken);

        return result;
    }
}
