using TodoPlugin.Core;
using yopet.Sdk.Ai;

namespace TodoPlugin.Sources;

/// <summary>
/// 待办输入源。邮件只是第一个实现；以后接 Agent、文件、GitHub、Jira 等，
/// 都实现这个接口并产出 <see cref="TodoDraft"/>，存储与界面无需改动。
/// </summary>
public interface ITodoSource
{
    /// <summary>稳定标识（email / agent / file ...）。</summary>
    string Id { get; }

    /// <summary>展示名。</summary>
    string Name { get; }

    Task<TodoSourceResult> CollectAsync(TodoSourceContext context, CancellationToken cancellationToken);
}

public sealed class TodoSourceContext
{
    public required TodoOptions Options { get; init; }

    public required DateTimeOffset Now { get; init; }

    /// <summary>宿主 AI 能力；为 null 或没有可用来源时，来源应退回离线模板。</summary>
    public IAiChatService? Ai { get; init; }

    public Action<string>? Warn { get; init; }
}

public sealed class TodoSourceResult
{
    private readonly object _warnGate = new();

    public List<TodoDraft> Drafts { get; } = new();

    /// <summary>本次读到的邮件汇总（含原文信息），供工作区做邮件 ↔ 票据关联。</summary>
    public List<TodoPlugin.Summarization.MailSummary> Summaries { get; } = new();

    public List<string> Warnings { get; } = new();

    /// <summary>同事回复已修复/已解决的邮件 SourceKey；导入后把已有待办置为 Done。</summary>
    public List<string> AutoClosedSourceKeys { get; } = new();

    /// <summary>本次使用的汇总引擎等说明（用于气泡展示）。</summary>
    public string Note { get; set; } = "";

    public int ScannedMails { get; set; }

    /// <summary>来源当前不可用（例如浏览器未登录），上层可回退到其它来源。</summary>
    public bool Unavailable { get; set; }

    public void Warn(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        // 汇总任务是并发的，提示列表必须串行写入
        lock (_warnGate)
        {
            Warnings.Add(message);
        }
    }
}
