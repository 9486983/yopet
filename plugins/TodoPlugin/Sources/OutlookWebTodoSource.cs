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
                    return await BuildAsync(snapshot, context, result, cancellationToken);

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
