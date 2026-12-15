namespace TodoPlugin.Devops;

/// <summary>一个 Azure DevOps 工作项（票据）的本地快照。DevOps 是事实来源，本地只缓存展示所需字段。</summary>
public sealed class DevopsTicket
{
    public int Id { get; set; }

    public string Org { get; set; } = "";

    public string Project { get; set; } = "";

    public string Title { get; set; } = "";

    public string WorkItemType { get; set; } = "";

    public string State { get; set; } = "";

    public string Reason { get; set; } = "";

    public string AssignedTo { get; set; } = "";

    public string AssignedEmail { get; set; } = "";

    public string CreatedBy { get; set; } = "";

    public string ChangedBy { get; set; } = "";

    public int? Priority { get; set; }

    public string Severity { get; set; } = "";

    public List<string> Tags { get; set; } = new();

    public string AreaPath { get; set; } = "";

    public string IterationPath { get; set; } = "";

    public DateTimeOffset? CreatedAt { get; set; }

    public DateTimeOffset? ChangedAt { get; set; }

    public DateTimeOffset? DueAt { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }

    public string Description { get; set; } = "";

    public string ReproSteps { get; set; } = "";

    public string AcceptanceCriteria { get; set; } = "";

    public string History { get; set; } = "";

    public List<DevopsComment> Comments { get; set; } = new();

    public string Url { get; set; } = "";

    /// <summary>用于持久化和关联的稳定键（当前项目内唯一）。</summary>
    public string Key => Id.ToString();

    public bool IsClosed => IsClosedState(State);

    public bool IsResolved => string.Equals(State, "Resolved", StringComparison.OrdinalIgnoreCase);

    public static bool IsClosedState(string? state) =>
        state is not null
        && (state.Equals("Closed", StringComparison.OrdinalIgnoreCase)
            || state.Equals("Done", StringComparison.OrdinalIgnoreCase)
            || state.Equals("Removed", StringComparison.OrdinalIgnoreCase)
            || state.Equals("Completed", StringComparison.OrdinalIgnoreCase));

    public static bool IsDoingState(string? state) =>
        state is not null
        && (state.Equals("In Progress", StringComparison.OrdinalIgnoreCase)
            || state.Equals("Committed", StringComparison.OrdinalIgnoreCase)
            || state.Equals("Approved", StringComparison.OrdinalIgnoreCase));

    public DevopsTicket Clone() => new()
    {
        Id = Id,
        Org = Org,
        Project = Project,
        Title = Title,
        WorkItemType = WorkItemType,
        State = State,
        Reason = Reason,
        AssignedTo = AssignedTo,
        AssignedEmail = AssignedEmail,
        CreatedBy = CreatedBy,
        ChangedBy = ChangedBy,
        Priority = Priority,
        Severity = Severity,
        Tags = new List<string>(Tags),
        AreaPath = AreaPath,
        IterationPath = IterationPath,
        CreatedAt = CreatedAt,
        ChangedAt = ChangedAt,
        DueAt = DueAt,
        ResolvedAt = ResolvedAt,
        Description = Description,
        ReproSteps = ReproSteps,
        AcceptanceCriteria = AcceptanceCriteria,
        History = History,
        Comments = Comments.Select(comment => comment.Clone()).ToList(),
        Url = Url,
    };
}

public sealed class DevopsComment
{
    public string Author { get; set; } = "";

    public DateTimeOffset? Date { get; set; }

    public string Text { get; set; } = "";

    public DevopsComment Clone() => new() { Author = Author, Date = Date, Text = Text };
}

/// <summary>Azure DevOps 拉取结果（含账号邮箱，用于「我负责的」筛选）。</summary>
public sealed class DevopsFetchResult
{
    public List<DevopsTicket> Tickets { get; } = new();

    public string MyEmail { get; set; } = "";

    public string Note { get; set; } = "";
}

public sealed class DevopsException : Exception
{
    public int? Status { get; }

    public DevopsException(string message, int? status = null) : base(message)
    {
        Status = status;
    }

    public DevopsException(string message, Exception inner) : base(message)
    {
        Status = null;
    }
}
