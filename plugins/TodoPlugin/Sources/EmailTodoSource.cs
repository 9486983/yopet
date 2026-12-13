using TodoPlugin.Core;
using TodoPlugin.Mail;
using TodoPlugin.Summarization;

namespace TodoPlugin.Sources;

/// <summary>
/// 邮件来源：扫描导入目录（或拖入的文件），用汇总引擎把邮件整理成统一待办草稿。
/// 只有需要本人行动的邮件才会进入待办清单。
/// </summary>
public sealed class EmailTodoSource : ITodoSource
{
    private readonly HttpClient _http;

    public EmailTodoSource(HttpClient http)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public string Id => "email";

    public string Name => "邮件";

    public async Task<TodoSourceResult> CollectAsync(TodoSourceContext context, CancellationToken cancellationToken)
    {
        var result = new TodoSourceResult();

        var mails = context.ExplicitFiles is { Count: > 0 }
            ? LoadExplicit(context, result)
            : LoadFromInbox(context, result);

        result.ScannedMails = mails.Count;
        if (mails.Count == 0) return result;

        var selection = SummarizerFactory.Create(context.Options, _http, message =>
        {
            result.Warn(message);
            context.Warn?.Invoke(message);
        });
        result.Note = selection.Note;

        var summarizeContext = new SummarizeContext
        {
            Options = context.Options,
            Now = context.Now,
            WindowStart = context.Now.AddHours(-Math.Max(1, context.Options.WindowHours)),
        };

        using var gate = new SemaphoreSlim(4);
        var tasks = mails.Select(async mail =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(context.Options.TimeoutSeconds + 30));

                return await selection.Summarizer.SummarizeAsync(mail, summarizeContext, timeout.Token);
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
            var draft = TodoDraftFactory.FromSummary(summary);
            if (draft is not null) result.Drafts.Add(draft);
        }

        return result;
    }

    private static IReadOnlyList<MailItem> LoadFromInbox(TodoSourceContext context, TodoSourceResult result) =>
        new MailLoader().Load(
            new[] { context.Options.InboxDirectory },
            context.Options.WindowHours,
            context.Options.MaxMails,
            context.Now,
            message =>
            {
                result.Warn(message);
                context.Warn?.Invoke(message);
            });

    private static IReadOnlyList<MailItem> LoadExplicit(TodoSourceContext context, TodoSourceResult result)
    {
        var byThread = new Dictionary<string, (MailItem Mail, DateTimeOffset Stamp)>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in context.ExplicitFiles!)
        {
            if (!File.Exists(file))
            {
                result.Warn($"{Path.GetFileName(file)}：文件不存在");
                continue;
            }

            var extension = Path.GetExtension(file);
            try
            {
                MailItem? mail = extension.ToLowerInvariant() switch
                {
                    ".eml" => EmlReader.Read(file),
                    ".md" or ".txt" => TextMailReader.Read(file, new DateTimeOffset(File.GetLastWriteTime(file))),
                    ".msg" => null,
                    _ => null,
                };

                if (extension.Equals(".msg", StringComparison.OrdinalIgnoreCase))
                {
                    result.Warn($"{Path.GetFileName(file)}：暂不支持 .msg，请先用「邮件转 Markdown」转换");
                    continue;
                }

                if (mail is null)
                {
                    result.Warn($"{Path.GetFileName(file)}：不是支持的邮件格式");
                    continue;
                }

                var stamp = mail.Date ?? new DateTimeOffset(File.GetLastWriteTime(file));
                var key = mail.ThreadKey;
                if (!byThread.TryGetValue(key, out var existing) || stamp > existing.Stamp)
                    byThread[key] = (mail, stamp);
            }
            catch (Exception ex)
            {
                result.Warn($"{Path.GetFileName(file)}：解析失败（{ex.Message}）");
            }
        }

        return byThread.Values
            .OrderByDescending(item => item.Stamp)
            .Take(Math.Clamp(context.Options.MaxMails, 1, 200))
            .Select(item => item.Mail)
            .ToList();
    }
}
