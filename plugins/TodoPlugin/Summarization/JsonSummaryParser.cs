using System.Text.Json;
using TodoPlugin.Core;
using TodoPlugin.Mail;

namespace TodoPlugin.Summarization;

/// <summary>
/// 解析模型返回的 JSON。模型偶尔会带解释或代码块，这里做容错；
/// 实在解析不出来就退回离线汇总，保证单封邮件不会中断整次导入。
/// </summary>
public static class JsonSummaryParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public static MailSummary Parse(string raw, MailItem mail, SummarizeContext context, string engine)
    {
        var json = ExtractJson(raw);
        if (json is null)
            return WithEngine(OfflineSummarizer.Summarize(mail, context, engine), engine, "模型未返回可解析的 JSON，已使用离线总结");

        try
        {
            var payload = JsonSerializer.Deserialize<RawSummary>(json, JsonOptions);
            if (payload is null)
                return WithEngine(OfflineSummarizer.Summarize(mail, context, engine), engine, "模型返回空 JSON，已使用离线总结");

            var fallback = OfflineSummarizer.Summarize(mail, context, engine);

            var summary = payload.Summary?.Trim();
            if (string.IsNullOrWhiteSpace(summary)) summary = fallback.Summary;

            var action = payload.Action?.Trim();
            if (string.IsNullOrWhiteSpace(action)) action = fallback.Action;

            var oneLine = payload.OneLine?.Trim();
            if (string.IsNullOrWhiteSpace(oneLine)) oneLine = fallback.OneLine;

            var status = string.IsNullOrWhiteSpace(payload.Status)
                ? fallback.Status
                : SummaryVocabulary.NormalizeStatus(payload.Status);

            var focus = payload.Focus ?? fallback.Focus;
            var focusReason = payload.FocusReason?.Trim() ?? "";
            if (focus && focusReason.Length == 0) focusReason = "涉及本人职责范围";

            var tags = (payload.Tags ?? new List<string>())
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim())
                .Where(tag => tag.Length <= 16)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();

            return new MailSummary
            {
                Mail = mail,
                Category = SummaryVocabulary.NormalizeCategory(payload.Category),
                Focus = focus,
                FocusReason = focusReason,
                NeedMe = SummaryVocabulary.NormalizeNeedMe(payload.NeedMe),
                Action = action,
                Summary = summary,
                Status = status,
                StatusNote = payload.StatusNote?.Trim() ?? "",
                OneLine = oneLine,
                TodoTitle = payload.TodoTitle?.Trim() ?? "",
                DueDate = TodoDraft.NormalizeDueAt(payload.DueDate) ?? "",
                Tags = tags,
                Engine = engine,
            };
        }
        catch (JsonException)
        {
            return WithEngine(OfflineSummarizer.Summarize(mail, context, engine), engine, "模型返回的 JSON 格式不合法，已使用离线总结");
        }
    }

    private static MailSummary WithEngine(MailSummary summary, string engine, string note)
    {
        summary.Engine = engine + "（回退）";
        if (summary.StatusNote.Length == 0) summary.StatusNote = note;
        return summary;
    }

    private static string? ExtractJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var text = raw.Trim();

        // 去掉 ```json ... ``` 代码块
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = text.IndexOf('\n');
            if (firstLineEnd > 0) text = text[(firstLineEnd + 1)..];
            var fence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) text = text[..fence];
            text = text.Trim();
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : null;
    }

    private sealed class RawSummary
    {
        public string? Category { get; set; }
        public bool? Focus { get; set; }
        public string? FocusReason { get; set; }
        public string? NeedMe { get; set; }
        public string? Action { get; set; }
        public string? Summary { get; set; }
        public string? Status { get; set; }
        public string? StatusNote { get; set; }
        public string? OneLine { get; set; }
        public string? TodoTitle { get; set; }
        public string? DueDate { get; set; }
        public List<string>? Tags { get; set; }
    }
}
