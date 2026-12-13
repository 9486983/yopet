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

    /// <summary>可选：显式文件列表（拖放导入时使用），为空则扫描配置目录。</summary>
    public IReadOnlyList<string>? ExplicitFiles { get; init; }

    /// <summary>宿主 AI 能力；为 null 或没有可用来源时，来源应退回离线模板。</summary>
    public IAiChatService? Ai { get; init; }

    public Action<string>? Warn { get; init; }
}

public sealed class TodoSourceResult
{
    private readonly object _warnGate = new();

    public List<TodoDraft> Drafts { get; } = new();

    public List<string> Warnings { get; } = new();

    /// <summary>本次使用的汇总引擎等说明（用于气泡展示）。</summary>
    public string Note { get; set; } = "";

    public int ScannedMails { get; set; }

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
