using System.Text.Json;
using System.Text.RegularExpressions;
using TodoPlugin.Core;
using TodoPlugin.Devops;
using yopet.Sdk.Ai;

namespace TodoPlugin.Workspace;

public sealed class LinkRunResult
{
    public List<TicketEmailLink> Links { get; } = new();

    public string Note { get; set; } = "";

    public int AiLinked { get; set; }

    public int ExplicitLinked { get; set; }

    public int KeywordLinked { get; set; }
}

/// <summary>
/// 邮件 ↔ 票据语义关联器。三层策略，按可信度从高到低：
/// 1. 显式编号：邮件里出现票据编号 / 工作项链接；
/// 2. AI 语义：把邮件摘要和票据摘要交给宿主 AI 能力配对；
/// 3. 本地关键词 / 编号 / 标题回退：AI 不可用时仍然能工作。
/// 每封邮件最多保留一个主关联，置信度最高者胜出。
/// </summary>
public static class TicketEmailLinker
{
    private const double AiAcceptThreshold = 0.55;
    private const double KeywordAcceptThreshold = 0.45;
    private const int MaxAiEmails = 40;
    private const int MaxAiTickets = 50;
    private const int AiBatchSize = 18;

    private static readonly Regex UrlIdRegex = new(
        @"(?:workitems|_workitems)/edit/(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PrefixedIdRegex = new(
        @"(?:ab#|#|\bwi\s*[:#]?\s*|\bwork\s*item\s*#?\s*|\bworkitem\s*#?\s*|\bbug\s*#?\s*|\bticket\s*#?\s*|票据\s*#?\s*|需求\s*#?\s*|缺陷\s*#?\s*)(\d{2,6})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BareIdRegex = new(
        @"(?<![\w-])(\d{4,6})(?![\w-])",
        RegexOptions.Compiled);

    private static readonly Regex TokenRegex = new(
        @"[a-z0-9][a-z0-9_-]{2,}",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CjkRunRegex = new(
        @"[\u4e00-\u9fff]+",
        RegexOptions.Compiled);

    private static readonly Regex CodeRegex = new(
        @"[A-Za-z0-9][A-Za-z0-9-]{3,}",
        RegexOptions.Compiled);

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "from", "that", "this", "have", "has", "was", "were", "will",
        "would", "could", "should", "not", "but", "are", "you", "your", "our", "their", "they",
        "them", "there", "here", "what", "when", "where", "which", "who", "how", "all", "any",
        "can", "into", "out", "about", "after", "before", "over", "under", "please", "thanks",
        "thank", "regards", "mail", "email", "update", "updated", "new", "issue", "issues",
        "bug", "bugs", "error", "problem", "need", "needs", "request", "user", "using", "used",
        "item", "items", "re", "fw", "fwd", "sent", "subject", "message", "notification",
    };

    public static async Task<LinkRunResult> LinkAsync(
        IReadOnlyList<DevopsTicket> tickets,
        IReadOnlyList<WorkspaceEmail> emails,
        IAiChatService? ai,
        string? providerId,
        string? model,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var result = new LinkRunResult();
        var ticketList = tickets.Where(ticket => ticket.Id > 0).ToList();
        var emailList = emails
            .Where(email => !email.IsMeeting && !string.IsNullOrWhiteSpace(email.Id))
            .ToList();

        if (ticketList.Count == 0 || emailList.Count == 0) return result;

        var ticketById = ticketList
            .GroupBy(ticket => ticket.Id)
            .ToDictionary(group => group.Key, group => group.First());
        var knownIds = ticketById.Keys.ToHashSet();

        var explicitMatches = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var email in emailList)
        {
            var ids = ExtractExplicitTicketIds(email.Subject, knownIds, allowBare: true)
                .Concat(ExtractExplicitTicketIds(email.Body, knownIds, allowBare: false))
                .Concat(ExtractExplicitTicketIds(email.SummaryText + " " + email.Action + " " + email.TodoTitle, knownIds, allowBare: false));
            var match = ids.FirstOrDefault(id => knownIds.Contains(id));
            if (match > 0) explicitMatches[email.Id] = match;
        }

        // 本地关键词候选（全部邮件都会算一遍，作为 AI 不可用时的回退）
        var keywordMatches = new Dictionary<string, KeywordMatch>(StringComparer.OrdinalIgnoreCase);
        foreach (var email in emailList)
        {
            if (explicitMatches.ContainsKey(email.Id)) continue;
            var best = BestKeywordMatch(email, ticketList);
            if (best is not null) keywordMatches[email.Id] = best.Value;
        }

        // AI 语义配对：优先处理还没有显式关联的最近邮件
        var aiMatches = new Dictionary<string, AiMatch>(StringComparer.OrdinalIgnoreCase);
        var aiNote = "";
        if (ai is not null)
        {
            var unresolved = emailList
                .Where(email => !explicitMatches.ContainsKey(email.Id))
                .OrderByDescending(email => email.Date ?? email.UpdatedAt)
                .Take(MaxAiEmails)
                .ToList();
            var ticketPool = ticketList
                .OrderByDescending(ticket => ticket.ChangedAt ?? ticket.CreatedAt ?? DateTimeOffset.MinValue)
                .Take(MaxAiTickets)
                .ToList();

            aiNote = await RunAiAsync(unresolved, ticketPool, ai, providerId, model, aiMatches, cancellationToken);
        }
        else
        {
            aiNote = "离线关键词匹配（未连接 AI 服务）";
        }

        // 合并：显式 > 高置信 AI / 强关键词 > 关键词
        foreach (var email in emailList)
        {
            TicketEmailLink? link = null;

            if (explicitMatches.TryGetValue(email.Id, out var explicitId))
            {
                link = new TicketEmailLink
                {
                    TicketKey = explicitId.ToString(),
                    EmailId = email.Id,
                    Confidence = 1.0,
                    Method = "explicit",
                    Reason = "邮件中提到了票据 #" + explicitId,
                    UpdatedAt = now,
                };
                result.ExplicitLinked++;
            }
            else
            {
                keywordMatches.TryGetValue(email.Id, out var keyword);
                var keywordTicket = keyword.Ticket;
                aiMatches.TryGetValue(email.Id, out var aiMatch);

                var aiTicketId = aiMatch.TicketId;
                var aiValid = aiTicketId is { } candidateId
                              && ticketById.ContainsKey(candidateId)
                              && Math.Clamp(aiMatch.Confidence, 0, 1) >= AiAcceptThreshold;
                var aiConfidence = aiValid ? Math.Clamp(aiMatch.Confidence, 0, 1) : 0;
                var keywordValid = keywordTicket is not null && keyword.Score >= KeywordAcceptThreshold;

                if (aiValid && keywordValid && keywordTicket is not null)
                {
                    if (keywordTicket.Id == aiTicketId)
                    {
                        link = BuildLink(aiTicketId!.Value, email.Id, Math.Max(aiConfidence, keyword.Score), "ai",
                            aiMatch.Reason.Length > 0 ? aiMatch.Reason : keyword.Reason, now);
                        result.AiLinked++;
                    }
                    else if (keyword.Strong && keyword.Score >= aiConfidence)
                    {
                        // 关键词有强证据（编号 / 标题一致）且分数不低于 AI 时，以本地证据为准
                        link = BuildLink(keywordTicket.Id, email.Id, keyword.Score, "keyword", keyword.Reason, now);
                        result.KeywordLinked++;
                    }
                    else
                    {
                        link = BuildLink(aiTicketId!.Value, email.Id, aiConfidence, "ai",
                            aiMatch.Reason.Length > 0 ? aiMatch.Reason : "语义关联", now);
                        result.AiLinked++;
                    }
                }
                else if (aiValid)
                {
                    link = BuildLink(aiTicketId!.Value, email.Id, aiConfidence, "ai",
                        aiMatch.Reason.Length > 0 ? aiMatch.Reason : "语义关联", now);
                    result.AiLinked++;
                }
                else if (keywordValid && keywordTicket is not null)
                {
                    link = BuildLink(keywordTicket.Id, email.Id, keyword.Score, "keyword", keyword.Reason, now);
                    result.KeywordLinked++;
                }
            }

            if (link is not null) result.Links.Add(link);
        }

        var parts = new List<string>();
        if (result.ExplicitLinked > 0) parts.Add("编号 " + result.ExplicitLinked);
        if (result.AiLinked > 0) parts.Add("AI " + result.AiLinked);
        if (result.KeywordLinked > 0) parts.Add("关键词 " + result.KeywordLinked);
        result.Note = aiNote + (parts.Count > 0 ? " · 已关联 " + string.Join("/", parts) : " · 尚未发现匹配");

        return result;
    }

    private static TicketEmailLink BuildLink(int ticketId, string emailId, double confidence, string method, string reason, DateTimeOffset now) =>
        new()
        {
            TicketKey = ticketId.ToString(),
            EmailId = emailId,
            Confidence = Math.Round(Math.Clamp(confidence, 0, 1), 2),
            Method = method,
            Reason = reason,
            UpdatedAt = now,
        };

    // ──────────────────────────────────────────────
    //  显式编号
    // ──────────────────────────────────────────────

    public static IReadOnlyList<int> ExtractExplicitTicketIds(
        string? text,
        IReadOnlySet<int> knownIds,
        bool allowBare)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<int>();

        var found = new List<int>();

        foreach (Match match in UrlIdRegex.Matches(text))
        {
            if (int.TryParse(match.Groups[1].Value, out var id) && knownIds.Contains(id) && !found.Contains(id))
                found.Add(id);
        }

        foreach (Match match in PrefixedIdRegex.Matches(text))
        {
            if (int.TryParse(match.Groups[1].Value, out var id) && knownIds.Contains(id) && !found.Contains(id))
                found.Add(id);
        }

        if (allowBare)
        {
            foreach (Match match in BareIdRegex.Matches(text))
            {
                if (int.TryParse(match.Groups[1].Value, out var id) && knownIds.Contains(id) && !found.Contains(id))
                    found.Add(id);
            }
        }

        return found;
    }

    // ──────────────────────────────────────────────
    //  本地关键词 / 编号 / 标题
    // ──────────────────────────────────────────────

    public readonly record struct KeywordMatch(DevopsTicket? Ticket, double Score, string Reason, bool Strong);

    public static KeywordMatch? BestKeywordMatch(WorkspaceEmail email, IReadOnlyList<DevopsTicket> tickets)
    {
        KeywordMatch? best = null;
        foreach (var ticket in tickets)
        {
            var match = ScoreKeyword(email, ticket);
            if (match.Score <= 0) continue;
            if (best is null || match.Score > best.Value.Score) best = match;
        }

        return best is { } value && value.Score >= 0.28 ? value : null;
    }

    public static KeywordMatch ScoreKeyword(WorkspaceEmail email, DevopsTicket ticket)
    {
        var emailVector = BuildEmailVector(email);
        var ticketVector = BuildTicketVector(ticket);

        var dot = 0.0;
        var emailNorm = 0.0;
        var ticketNorm = 0.0;

        foreach (var (term, weight) in emailVector)
        {
            emailNorm += weight * weight;
            if (ticketVector.TryGetValue(term, out var other)) dot += weight * other;
        }
        foreach (var weight in ticketVector.Values) ticketNorm += weight * weight;

        var cosine = emailNorm > 0 && ticketNorm > 0 ? dot / (Math.Sqrt(emailNorm) * Math.Sqrt(ticketNorm)) : 0;

        var reason = "";
        var shared = emailVector.Keys
            .Where(term => ticketVector.ContainsKey(term))
            .OrderByDescending(term => Math.Min(emailVector[term], ticketVector[term]))
            .Take(3)
            .ToList();
        if (shared.Count > 0) reason = "关键词：" + string.Join(", ", shared);

        var strong = false;
        var score = cosine;

        // 编号一致：物料号 / 报价单号 / 工单号等
        var emailCodes = ExtractCodes(email.Subject + " " + email.SummaryText + " " + email.TodoTitle + " " + Truncate(email.Body, 1200));
        var ticketCodes = ExtractCodes(ticket.Title + " " + ticket.Description + " " + ticket.ReproSteps + " " + string.Join(" ", ticket.Comments.Select(comment => comment.Text)));
        var sharedCode = emailCodes.FirstOrDefault(code => ticketCodes.Contains(code));
        if (sharedCode is not null)
        {
            strong = true;
            score = Math.Max(score, 0.68);
            reason = "编号匹配：" + sharedCode.ToUpperInvariant();
        }

        // 标题完整出现
        var title = (ticket.Title ?? "").Trim();
        if (title.Length >= 8)
        {
            var haystack = (email.Subject + "\n" + email.SummaryText + "\n" + email.TodoTitle + "\n" + email.OneLine + "\n" + Truncate(email.Body, 2000))
                .ToLowerInvariant();
            if (haystack.Contains(title.ToLowerInvariant(), StringComparison.Ordinal))
            {
                strong = true;
                score = Math.Max(score, 0.8);
                reason = "标题一致";
            }
        }

        return new KeywordMatch(ticket, Math.Round(Math.Clamp(score, 0, 1), 3), reason, strong);
    }

    private static Dictionary<string, double> BuildEmailVector(WorkspaceEmail email)
    {
        var vector = new Dictionary<string, double>(StringComparer.Ordinal);
        AddWeighted(vector, email.Subject, 3.0);
        AddWeighted(vector, email.TodoTitle, 2.5);
        AddWeighted(vector, email.SummaryText, 2.0);
        AddWeighted(vector, email.Action, 2.0);
        AddWeighted(vector, email.OneLine, 1.5);
        AddWeighted(vector, string.Join(" ", email.Tags), 1.5);
        AddWeighted(vector, Truncate(email.Body, 700), 1.0);
        return vector;
    }

    private static Dictionary<string, double> BuildTicketVector(DevopsTicket ticket)
    {
        var vector = new Dictionary<string, double>(StringComparer.Ordinal);
        AddWeighted(vector, ticket.Title, 3.0);
        AddWeighted(vector, string.Join(" ", ticket.Tags), 2.0);
        AddWeighted(vector, ticket.AreaPath + " " + ticket.IterationPath, 1.0);
        AddWeighted(vector, Truncate(ticket.Description, 500), 1.0);
        AddWeighted(vector, Truncate(ticket.ReproSteps, 300), 0.8);
        AddWeighted(vector, Truncate(ticket.History, 300), 0.8);
        foreach (var comment in ticket.Comments.Take(4))
            AddWeighted(vector, Truncate(comment.Text, 200), 0.6);
        return vector;
    }

    private static void AddWeighted(Dictionary<string, double> vector, string? text, double weight)
    {
        foreach (var token in Tokenize(text))
        {
            vector[token] = Math.Min(5.0, vector.GetValueOrDefault(token) + weight);
        }
    }

    private static IEnumerable<string> Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;

        var lower = text.ToLowerInvariant();
        foreach (Match match in TokenRegex.Matches(lower))
        {
            var token = match.Value;
            if (token.Length < 3 || StopWords.Contains(token)) continue;
            yield return token.Trim('_', '-');
        }

        foreach (Match run in CjkRunRegex.Matches(lower))
        {
            var value = run.Value;
            if (value.Length == 1)
            {
                yield return value;
                continue;
            }

            for (var i = 0; i < value.Length - 1; i++)
                yield return value.Substring(i, 2);
        }
    }

    private static HashSet<string> ExtractCodes(string? text)
    {
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return codes;

        foreach (Match match in CodeRegex.Matches(text))
        {
            var code = match.Value.Trim('-');
            if (code.Length < 5) continue;
            if (!code.Any(char.IsDigit) || !code.Any(char.IsLetter)) continue;
            // 排除日期 / 年份
            if (code.Length == 10 && code.Count(ch => ch == '-') == 2) continue;
            codes.Add(code.ToLowerInvariant());
        }

        return codes;
    }

    private static string Truncate(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var value = text.Replace("\r\n", " ").Replace('\n', ' ').Trim();
        return value.Length <= max ? value : value[..max];
    }

    // ──────────────────────────────────────────────
    //  AI 语义配对
    // ──────────────────────────────────────────────

    private readonly record struct AiMatch(int? TicketId, double Confidence, string Reason);

    private static async Task<string> RunAiAsync(
        List<WorkspaceEmail> emails,
        List<DevopsTicket> tickets,
        IAiChatService ai,
        string? providerId,
        string? model,
        Dictionary<string, AiMatch> output,
        CancellationToken cancellationToken)
    {
        if (emails.Count == 0 || tickets.Count == 0) return "AI 语义匹配（无可配对项）";

        var configured = ai.Providers.Where(provider => provider.Configured).ToList();
        var provider = !string.IsNullOrWhiteSpace(providerId)
            ? configured.FirstOrDefault(item => string.Equals(item.Id, providerId.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? configured.FirstOrDefault()
            : configured.FirstOrDefault();
        if (provider is null) return "本地关键词匹配（AI 未配置）";

        var modelId = string.IsNullOrWhiteSpace(model) ? provider.DefaultModel : model.Trim();
        var system = BuildSystemPrompt();
        var ticketLines = string.Join("\n", tickets.Select(FormatTicketLine));

        var failed = false;
        for (var offset = 0; offset < emails.Count; offset += AiBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = emails.Skip(offset).Take(AiBatchSize).ToList();
            var user = "【工作项】\n" + ticketLines + "\n\n【邮件】\n" + string.Join("\n", batch.Select(FormatEmailLine));

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(120));

                var response = await ai.ChatAsync(
                    new AiChatRequest(
                        Messages: new[]
                        {
                            new AiChatMessage("system", system),
                            new AiChatMessage("user", user),
                        },
                        ProviderId: provider.Id,
                        Model: modelId,
                        Temperature: 0.1,
                        TimeoutSeconds: 120),
                    timeout.Token);

                if (!response.Success)
                {
                    failed = true;
                    continue;
                }

                ParseAiLinks(response.Content, output);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                failed = true;
            }
        }

        var name = provider.Name + " · " + modelId;
        return failed ? "AI 语义匹配部分失败（" + name + "），已回退关键词" : "AI 语义匹配（" + name + "）";
    }

    private static string BuildSystemPrompt() =>
        "你是待办助手的语义关联器，负责把邮件与 Azure DevOps 工作项（票据）配对。\n"
        + "规则：\n"
        + "1. 只有邮件确实在讨论同一个问题、功能、单据或缺陷时才配对；不确定就不要配对。\n"
        + "2. 一封邮件最多关联一个票据；一个票据可以关联多封邮件。\n"
        + "3. 重点比较主题、摘要、模块/功能名、报价单号、物料编号、错误现象、人员姓名。\n"
        + "4. 只输出 JSON，不要输出解释或代码块。格式：{\"links\":[{\"email\":\"<邮件id>\",\"ticket\":12345,\"confidence\":0.0,\"reason\":\"不超过20字\"}]}\n"
        + "5. 没有把握的邮件不要放进 links。";

    private static string FormatTicketLine(DevopsTicket ticket)
    {
        var parts = new List<string>
        {
            "- " + ticket.Id,
            string.IsNullOrWhiteSpace(ticket.WorkItemType) ? "工作项" : ticket.WorkItemType,
            string.IsNullOrWhiteSpace(ticket.State) ? "未知状态" : ticket.State,
        };
        if (!string.IsNullOrWhiteSpace(ticket.AssignedTo)) parts.Add("负责人:" + ticket.AssignedTo);
        if (ticket.Tags.Count > 0) parts.Add("标签:" + string.Join(",", ticket.Tags.Take(4)));
        parts.Add("标题:" + Truncate(ticket.Title, 160));

        var detail = !string.IsNullOrWhiteSpace(ticket.Description)
            ? ticket.Description
            : ticket.ReproSteps;
        if (!string.IsNullOrWhiteSpace(detail)) parts.Add("详情:" + Truncate(detail, 100));
        return string.Join(" | ", parts);
    }

    private static string FormatEmailLine(WorkspaceEmail email)
    {
        var parts = new List<string>
        {
            "- " + email.Id,
            email.DisplayDate,
            "发件人:" + (string.IsNullOrWhiteSpace(email.From) ? email.FromAddress : email.From),
            "主题:" + Truncate(email.Subject, 140),
        };
        if (!string.IsNullOrWhiteSpace(email.SummaryText)) parts.Add("摘要:" + Truncate(email.SummaryText, 100));
        if (!string.IsNullOrWhiteSpace(email.TodoTitle)) parts.Add("待办:" + Truncate(email.TodoTitle, 80));
        if (!string.IsNullOrWhiteSpace(email.Action)) parts.Add("行动:" + Truncate(email.Action, 80));
        if (!string.IsNullOrWhiteSpace(email.Body)) parts.Add("正文:" + Truncate(HtmlText.Clean(email.Body), 180));
        return string.Join(" | ", parts);
    }

    private static void ParseAiLinks(string content, Dictionary<string, AiMatch> output)
    {
        if (string.IsNullOrWhiteSpace(content)) return;

        var start = content.IndexOf('{');
        var end = content.LastIndexOf('}');
        if (start < 0 || end <= start) return;

        var json = content[start..(end + 1)];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("links", out var links) || links.ValueKind != JsonValueKind.Array)
                return;

            foreach (var item in links.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (!item.TryGetProperty("email", out var emailElement)) continue;
                var emailId = emailElement.ValueKind == JsonValueKind.String ? emailElement.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(emailId)) continue;

                int? ticketId = null;
                if (item.TryGetProperty("ticket", out var ticketElement))
                {
                    if (ticketElement.ValueKind == JsonValueKind.Number && ticketElement.TryGetInt32(out var number))
                        ticketId = number;
                    else if (ticketElement.ValueKind == JsonValueKind.String && int.TryParse(ticketElement.GetString(), out var parsed))
                        ticketId = parsed;
                }

                double confidence = 0;
                if (item.TryGetProperty("confidence", out var confidenceElement))
                {
                    if (confidenceElement.ValueKind == JsonValueKind.Number) confidence = confidenceElement.GetDouble();
                    else if (confidenceElement.ValueKind == JsonValueKind.String
                             && double.TryParse(confidenceElement.GetString(), System.Globalization.NumberStyles.Float,
                                 System.Globalization.CultureInfo.InvariantCulture, out var parsedConfidence))
                        confidence = parsedConfidence;
                }

                var reason = item.TryGetProperty("reason", out var reasonElement) && reasonElement.ValueKind == JsonValueKind.String
                    ? reasonElement.GetString()?.Trim() ?? ""
                    : "";

                if (!output.TryGetValue(emailId, out var existing)
                    || confidence > existing.Confidence)
                {
                    output[emailId] = new AiMatch(ticketId, confidence, reason);
                }
            }
        }
        catch (JsonException)
        {
            // 模型偶尔返回不合法 JSON：忽略这批结果，关键词仍可兜底
        }
    }
}
