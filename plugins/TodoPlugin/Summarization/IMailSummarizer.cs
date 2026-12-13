using TodoPlugin.Mail;

namespace TodoPlugin.Summarization;

/// <summary>单封邮件的汇总引擎。</summary>
public interface IMailSummarizer
{
    /// <summary>展示用引擎名（写入日报与日志）。</summary>
    string Name { get; }

    Task<MailSummary> SummarizeAsync(MailItem mail, SummarizeContext context, CancellationToken cancellationToken);
}
