using System.Text.RegularExpressions;
using TodoPlugin.Mail;

namespace TodoPlugin.Summarization;

/// <summary>
/// 不依赖网络的兜底汇总：按关键词分类、截取正文前几句。
/// 质量不如模型，但保证断网 / 未配置凭据时插件仍然可用。
/// </summary>
public sealed class OfflineSummarizer : IMailSummarizer
{
    private static readonly Regex SentenceBreak = new(
        @"(?<=[。！？!?；;])\s*|\n+",
        RegexOptions.Compiled);

    private static readonly string[] MeetingWords =
    [
        "会议", "邀请", "日程", "议程", "纪要", "会议室", "时间协调",
        "meeting", "invite", "calendar", "stand-up", "standup", "appointment",
    ];

    private static readonly string[] TodoWords =
    [
        "请", "麻烦", "需要你", "需要您", "审批", "确认", "回复", "提交", "截止",
        "deadline", "action", "approve", "approval", "confirm", "request", "review",
        "please", "asap", "urgent", "提醒", "待办", "跟进", "协助",
    ];

    private static readonly string[] ResolvedWords =
    [
        "已解决", "已修复", "已处理", "resolved", "fixed", "completed", "done",
    ];

    public string Name => "离线模板";

    public Task<MailSummary> SummarizeAsync(MailItem mail, SummarizeContext context, CancellationToken cancellationToken) =>
        Task.FromResult(Summarize(mail, context, Name));

    public static MailSummary Summarize(MailItem mail, SummarizeContext context, string engine)
    {
        var text = mail.Subject + "\n" + mail.Body;
        var category = Classify(text);
        var focus = MatchesAny(text, context.Options.FocusKeywords);

        var matchedKeyword = context.Options.FocusKeywords
            .FirstOrDefault(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        var needMe = category switch
        {
            SummaryVocabulary.Todo => SummaryVocabulary.Pending,
            SummaryVocabulary.Meeting => SummaryVocabulary.Pending,
            _ => SummaryVocabulary.No,
        };

        var status = category switch
        {
            SummaryVocabulary.Todo => SummaryVocabulary.Open,
            SummaryVocabulary.Meeting => SummaryVocabulary.Pending,
            _ => MatchesAny(text, ResolvedWords)
                ? SummaryVocabulary.Resolved
                : focus ? SummaryVocabulary.Pending : SummaryVocabulary.Closed,
        };

        var action = category switch
        {
            SummaryVocabulary.Todo => "请查看邮件并按需回复或处理（截止时间以邮件为准）",
            SummaryVocabulary.Meeting => "确认日程安排，决定是否参加",
            _ => "无需动作，知会即可",
        };

        var sentences = SentenceBreak.Split(mail.Body)
            .Select(sentence => sentence.Trim())
            .Where(sentence => sentence.Length > 0)
            .Take(3)
            .ToList();

        var summary = sentences.Count > 0
            ? string.Join("", sentences)
            : mail.Subject;

        if (summary.Length > 360) summary = summary[..360] + "…";
        if (summary.Length == 0) summary = "（无正文，仅根据主题判断）";

        var oneLine = sentences.Count > 0 ? sentences[0] : mail.Subject;
        if (oneLine.Length > 60) oneLine = oneLine[..60] + "…";

        var needsAction = category == SummaryVocabulary.Todo
                          || (focus && needMe != SummaryVocabulary.No);
        var todoTitle = needsAction
            ? (category == SummaryVocabulary.Meeting ? "确认会议：" + mail.Subject : mail.Subject)
            : "";
        if (todoTitle.Length > 30) todoTitle = todoTitle[..30];

        var tags = context.Options.FocusKeywords
            .Where(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToList();
        if (tags.Count == 0 && category != SummaryVocabulary.Fyi) tags.Add(category);

        return new MailSummary
        {
            Mail = mail,
            Category = category,
            Focus = focus,
            FocusReason = focus && !string.IsNullOrWhiteSpace(matchedKeyword)
                ? $"涉及重点关注：{matchedKeyword}"
                : "",
            NeedMe = needMe,
            Action = action,
            Summary = summary,
            Status = status,
            StatusNote = "",
            OneLine = oneLine,
            TodoTitle = todoTitle.Trim(),
            DueDate = FindDueDate(text, context.Now),
            Tags = tags,
            Engine = engine,
        };
    }

    private static readonly Regex IsoDate = new(@"\b(?<y>\d{4})-(?<m>\d{1,2})-(?<d>\d{1,2})\b", RegexOptions.Compiled);

    private static readonly Regex ChineseDate = new(@"(?<m>\d{1,2})\s*月\s*(?<d>\d{1,2})\s*[日号]", RegexOptions.Compiled);

    private static string FindDueDate(string text, DateTimeOffset now)
    {
        var iso = IsoDate.Match(text);
        if (iso.Success
            && DateOnly.TryParse($"{iso.Groups["y"].Value}-{iso.Groups["m"].Value}-{iso.Groups["d"].Value}", out var isoDate))
            return isoDate.ToString("yyyy-MM-dd");

        var chinese = ChineseDate.Match(text);
        if (chinese.Success
            && int.TryParse(chinese.Groups["m"].Value, out var month)
            && int.TryParse(chinese.Groups["d"].Value, out var day))
        {
            try
            {
                var date = new DateOnly(now.Year, month, day);
                if (date < DateOnly.FromDateTime(now.LocalDateTime).AddMonths(-2)) date = date.AddYears(1);
                return date.ToString("yyyy-MM-dd");
            }
            catch (ArgumentOutOfRangeException)
            {
                // 非法日期，忽略
            }
        }

        return "";
    }

    public static string Classify(string text)
    {
        if (MatchesAny(text, MeetingWords)) return SummaryVocabulary.Meeting;
        if (MatchesAny(text, TodoWords)) return SummaryVocabulary.Todo;
        return SummaryVocabulary.Fyi;
    }

    private static bool MatchesAny(string text, IEnumerable<string> words) =>
        words.Any(word => !string.IsNullOrWhiteSpace(word)
                          && text.Contains(word, StringComparison.OrdinalIgnoreCase));
}
