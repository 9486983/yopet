using TodoPlugin.Core;
using TodoPlugin.Mail;

namespace TodoPlugin.Summarization;

/// <summary>单封邮件经汇总引擎整理后的结果。</summary>
public sealed class MailSummary
{
    public required MailItem Mail { get; init; }

    /// <summary>待办 / 会议 / FYI</summary>
    public string Category { get; set; } = SummaryVocabulary.Fyi;

    public bool Focus { get; set; }

    public string FocusReason { get; set; } = "";

    /// <summary>是 / 否 / 待确认</summary>
    public string NeedMe { get; set; } = SummaryVocabulary.Pending;

    public string Action { get; set; } = "";

    public string Summary { get; set; } = "";

    /// <summary>未闭环 / 已闭环 / 已解决 / 待确认</summary>
    public string Status { get; set; } = SummaryVocabulary.Pending;

    public string StatusNote { get; set; } = "";

    /// <summary>一句话进展 / 待办要点。</summary>
    public string OneLine { get; set; } = "";

    /// <summary>提炼出的可执行待办标题（没有则为空）。</summary>
    public string TodoTitle { get; set; } = "";

    /// <summary>模型判断的截止日期（yyyy-MM-dd，可为空）。</summary>
    public string DueDate { get; set; } = "";

    public List<string> Tags { get; set; } = new();

    public string Engine { get; set; } = "";
}

/// <summary>一次汇总运行的上下文。</summary>
public sealed class SummarizeContext
{
    public required TodoOptions Options { get; init; }

    public required DateTimeOffset Now { get; init; }

    public required DateTimeOffset WindowStart { get; init; }

    /// <summary>当前登录账户显示名（用于判断哪些邮件直接点名本人）。</summary>
    public string AccountName { get; init; } = "";

    /// <summary>已发送文件夹里的主题，用于判断“本人是否已回复”。</summary>
    public IReadOnlyList<string> SentSubjects { get; init; } = Array.Empty<string>();
}

/// <summary>汇总引擎失败时抛出，由上层降级处理。</summary>
public sealed class SummarizerException : Exception
{
    public SummarizerException(string message) : base(message)
    {
    }

    public SummarizerException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>固定词表与取值归一化。</summary>
public static class SummaryVocabulary
{
    public const string Todo = "待办";
    public const string Meeting = "会议";
    public const string Fyi = "FYI";

    public const string Yes = "是";
    public const string No = "否";
    public const string Pending = "待确认";

    public const string Open = "未闭环";
    public const string Closed = "已闭环";
    public const string Resolved = "已解决";

    public static bool IsOpenStatus(string status) => status is Open or Pending;

    public static bool IsClosedStatus(string status) => status is Closed or Resolved;

    public static string NormalizeCategory(string? value)
    {
        var text = (value ?? "").Trim();

        if (text.Contains("会议", StringComparison.Ordinal)
            || text.Contains("meeting", StringComparison.OrdinalIgnoreCase))
            return Meeting;

        if (text.StartsWith("FYI", StringComparison.OrdinalIgnoreCase)
            || text.Contains("知会", StringComparison.Ordinal)
            || text.Contains("通知", StringComparison.Ordinal))
            return Fyi;

        if (text.Contains("待办", StringComparison.Ordinal)
            || text.Contains("todo", StringComparison.OrdinalIgnoreCase)
            || text.Contains("action", StringComparison.OrdinalIgnoreCase))
            return Todo;

        return Fyi;
    }

    public static string NormalizeNeedMe(string? value)
    {
        var text = (value ?? "").Trim();
        if (text is "是" or "yes" or "y" or "true") return Yes;
        if (text is "否" or "no" or "n" or "false") return No;
        return Pending;
    }

    public static string NormalizeStatus(string? value)
    {
        var text = (value ?? "").Trim();

        if (text.Contains("已解决", StringComparison.Ordinal)
            || text.Contains("resolved", StringComparison.OrdinalIgnoreCase))
            return Resolved;

        if (text.Contains("已闭环", StringComparison.Ordinal)
            || text.Contains("closed", StringComparison.OrdinalIgnoreCase))
            return Closed;

        if (text.Contains("未闭环", StringComparison.Ordinal)
            || text.Contains("open", StringComparison.OrdinalIgnoreCase))
            return Open;

        return Pending;
    }
}
