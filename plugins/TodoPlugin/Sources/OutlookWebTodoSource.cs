using TodoPlugin.Outlook;
using TodoPlugin.Summarization;

namespace TodoPlugin.Sources;

/// <summary>
/// 唯一邮件来源：已登录的 Outlook Web（收件箱 + 已发送）。
/// 不做本地文件兜底；浏览器不可用时明确报错，让用户先登录 Outlook。
/// </summary>
public sealed class OutlookWebTodoSource : ITodoSource
{
    public string Id => "outlook-web";

    public string Name => "Outlook 网页";

    public async Task<TodoSourceResult> CollectAsync(TodoSourceContext context, CancellationToken cancellationToken)
    {
        var result = new TodoSourceResult();

        OutlookReadResult snapshot;
        try
        {
            snapshot = await new AlmaIabOutlookReader()
                .ReadAsync(context.Now, context.Options.MaxMails, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.Unavailable = true;
            result.Note = "Outlook Web 读取失败：" + ex.Message;
            return result;
        }

        if (!snapshot.Available)
        {
            result.Unavailable = true;
            result.Note = snapshot.Error ?? "Outlook Web 当前不可用";
            return result;
        }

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
