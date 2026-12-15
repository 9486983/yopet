using TodoPlugin.Mail;
using TodoPlugin.Sources;

namespace TodoPlugin.Summarization;

/// <summary>把一批邮件并发汇总成待办草稿；Outlook Web 与本地文件共用。</summary>
public static class MailBatchSummarizer
{
    public static async Task RunAsync(
        IReadOnlyList<MailItem> mails,
        TodoSourceContext context,
        TodoSourceResult result,
        string accountName,
        IReadOnlyList<string> sentSubjects,
        CancellationToken cancellationToken)
    {
        if (mails.Count == 0) return;

        var summarizer = CreateSummarizer(context, result);
        var summarizeContext = new SummarizeContext
        {
            Options = context.Options,
            Now = context.Now,
            WindowStart = context.Now.AddHours(-Math.Max(1, context.Options.WindowHours)),
            AccountName = accountName,
            SentSubjects = sentSubjects,
        };

        using var gate = new SemaphoreSlim(4);
        var tasks = mails.Select(async mail =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                if (summarizer is null)
                    return OfflineSummarizer.Summarize(mail, summarizeContext, "离线模板");

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(150));

                return await summarizer.SummarizeAsync(mail, summarizeContext, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                result.Warn($"「{mail.Subject}」汇总超时，已使用离线模板");
                return OfflineSummarizer.Summarize(mail, summarizeContext, "离线模板（回退）");
            }
            catch (Exception ex)
            {
                result.Warn($"「{mail.Subject}」汇总失败（{ex.Message}），已使用离线模板");
                return OfflineSummarizer.Summarize(mail, summarizeContext, "离线模板（回退）");
            }
            finally
            {
                gate.Release();
            }
        });

        var summaries = await Task.WhenAll(tasks);

        foreach (var summary in summaries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Summaries.Add(summary);

            // 已有待办对应的邮件如果被同事回复“已修复/已解决”，导入时自动置为 Done。
            // 会话后续被归为 FYI（例如只是回复同事、无需本人行动）也视为闭环。
            // 先登记闭环，避免回复同时被 AI 判成待办时又被当成一条新任务。
            var shouldAutoClose = ShouldAutoClose(summary)
                || (summary.Category == SummaryVocabulary.Fyi
                    && summary.NeedMe != SummaryVocabulary.Yes);
            if (shouldAutoClose)
                result.AutoClosedSourceKeys.Add("email:" + summary.Mail.Id);

            var draft = TodoDraftFactory.FromSummary(summary);
            if (draft is not null)
                result.Drafts.Add(draft);
        }
    }

    private static bool ShouldAutoClose(MailSummary summary)
    {
        if (SummaryVocabulary.IsClosedStatus(summary.Status)) return true;

        var text = summary.Summary + " " + summary.StatusNote + " " + summary.Mail.Body;

        // 否定句优先，避免把“尚未修复”误判成已修复
        if (text.Contains("not fixed", StringComparison.OrdinalIgnoreCase)
            || text.Contains("not resolved", StringComparison.OrdinalIgnoreCase)
            || text.Contains("未修复", StringComparison.Ordinal)
            || text.Contains("尚未解决", StringComparison.Ordinal)
            || text.Contains("还没修", StringComparison.Ordinal))
            return false;

        // 明确的“已修复 / 已解决”优先于 NeedMe，避免回复被继续当成待办
        return text.Contains("已修复", StringComparison.Ordinal)
               || text.Contains("已解决", StringComparison.Ordinal)
               || text.Contains("fixed", StringComparison.OrdinalIgnoreCase)
               || text.Contains("resolved", StringComparison.OrdinalIgnoreCase);
    }

    private static IMailSummarizer? CreateSummarizer(TodoSourceContext context, TodoSourceResult result)
    {
        if (context.Ai is null)
        {
            result.Note = "离线模板（未连接 AI 服务）";
            return null;
        }

        if (!context.Ai.Providers.Any(provider => provider.Configured))
        {
            result.Note = "离线模板（AI 未配置）";
            return null;
        }

        try
        {
            var summarizer = new AiChatSummarizer(
                context.Ai,
                context.Options.AiProviderId,
                context.Options.AiModel);

            result.Note = summarizer.Name;
            return summarizer;
        }
        catch (Exception ex)
        {
            result.Warn($"AI 来源不可用（{ex.Message}），已使用离线模板");
            result.Note = "离线模板（AI 不可用）";
            return null;
        }
    }
}
