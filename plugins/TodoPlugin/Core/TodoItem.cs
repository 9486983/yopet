namespace TodoPlugin.Core;

/// <summary>待办状态（持久化用稳定英文值，界面再本地化）。</summary>
public static class TodoStatus
{
    public const string Open = "open";
    public const string Doing = "doing";
    public const string Done = "done";
    public const string Cancelled = "cancelled";

    public static bool IsClosed(string status) => status is Done or Cancelled;

    public static string Normalize(string? status) => (status ?? "").Trim().ToLowerInvariant() switch
    {
        "doing" or "inprogress" or "in-progress" => Doing,
        "done" or "completed" or "finished" => Done,
        "cancelled" or "canceled" or "dropped" => Cancelled,
        _ => Open,
    };
}

/// <summary>优先级（持久化用稳定英文值）。</summary>
public static class TodoPriority
{
    public const string High = "high";
    public const string Normal = "normal";
    public const string Low = "low";

    public static int Order(string? priority) => (priority ?? "").ToLowerInvariant() switch
    {
        High => 0,
        Low => 2,
        _ => 1,
    };

    public static string Normalize(string? priority) => (priority ?? "").Trim().ToLowerInvariant() switch
    {
        "high" or "p1" or "urgent" => High,
        "low" or "p3" or "later" => Low,
        _ => Normal,
    };
}

/// <summary>持久化的待办事项。</summary>
public sealed class TodoItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    public string Title { get; set; } = "";

    public string Description { get; set; } = "";

    public string Status { get; set; } = TodoStatus.Open;

    public string Priority { get; set; } = TodoPriority.Normal;

    public List<string> Tags { get; set; } = new();

    /// <summary>来源：email / manual / agent / file。</summary>
    public string Source { get; set; } = "manual";

    /// <summary>来源内的稳定键（用于重复导入时不重复建条目）。</summary>
    public string SourceKey { get; set; } = "";

    /// <summary>来源引用（邮件链接、文件路径等）。</summary>
    public string SourceRef { get; set; } = "";

    /// <summary>截止日期（yyyy-MM-dd，可空）。</summary>
    public string? DueAt { get; set; }

    /// <summary>来自邮件的分类：待办 / 会议 / FYI。</summary>
    public string Category { get; set; } = "";

    public bool Focus { get; set; }

    /// <summary>邮件收到时间（手动待办为创建时间）；看板日期筛选按 CreatedAt（加入应用的时间）。</summary>
    public DateTimeOffset? ReceivedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public DateTimeOffset? CompletedAt { get; set; }

    public string Engine { get; set; } = "";

    public TodoItem Clone() => new()
    {
        Id = Id,
        Title = Title,
        Description = Description,
        Status = Status,
        Priority = Priority,
        Tags = new List<string>(Tags),
        Source = Source,
        SourceKey = SourceKey,
        SourceRef = SourceRef,
        DueAt = DueAt,
        Category = Category,
        Focus = Focus,
        ReceivedAt = ReceivedAt,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        CompletedAt = CompletedAt,
        Engine = Engine,
    };

    public bool IsOverdue(DateTimeOffset now)
    {
        if (TodoStatus.IsClosed(Status) || string.IsNullOrWhiteSpace(DueAt)) return false;
        return DateOnly.TryParse(DueAt, out var due) && due < DateOnly.FromDateTime(now.LocalDateTime);
    }
}

/// <summary>
/// 统一输入模型：任何来源（邮件 / 手动 / Agent / 文件）都先转成 TodoDraft，
/// 再由 <see cref="TodoStore"/> 去重、落盘。新增来源不需要改存储和界面。
/// </summary>
public sealed class TodoDraft
{
    public required string Title { get; init; }

    public string Description { get; init; } = "";

    /// <summary>初始状态；已存在的条目再次导入时不会改状态。</summary>
    public string Status { get; init; } = TodoStatus.Open;

    public string Source { get; init; } = "manual";

    /// <summary>同一会话里的回复消息；不覆盖原待办，也不会单独新增一条。</summary>
    public bool IsReply { get; init; }

    public string SourceKey { get; init; } = "";

    public string SourceRef { get; init; } = "";

    public string? DueAt { get; init; }

    /// <summary>邮件收到时间；手动待办为空，落盘时回退到创建时间。</summary>
    public DateTimeOffset? ReceivedAt { get; init; }

    public string Priority { get; init; } = TodoPriority.Normal;

    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();

    public string Category { get; init; } = "";

    public bool Focus { get; init; }

    public string Engine { get; init; } = "";

    public TodoItem ToItem(DateTimeOffset now)
    {
        var status = TodoStatus.Normalize(Status);

        return new TodoItem
        {
            Title = Title.Trim(),
            Description = Description.Trim(),
            Status = status,
            Priority = TodoPriority.Normalize(Priority),
            Tags = Tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim()).Distinct().Take(6).ToList(),
            Source = Source,
            SourceKey = SourceKey,
            SourceRef = SourceRef,
            DueAt = NormalizeDueAt(DueAt),
            Category = Category,
            Focus = Focus,
            ReceivedAt = ReceivedAt ?? now,
            CreatedAt = now,
            UpdatedAt = now,
            CompletedAt = TodoStatus.IsClosed(status) ? now : null,
            Engine = Engine,
        };
    }

    public static string? NormalizeDueAt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var value = raw.Trim();
        if (DateOnly.TryParse(value, out var date)) return date.ToString("yyyy-MM-dd");

        // 模型偶尔会返回完整的 ISO 时间，取日期部分
        return DateTimeOffset.TryParse(value, out var timestamp)
            ? timestamp.ToString("yyyy-MM-dd")
            : null;
    }
}
