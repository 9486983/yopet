using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TodoPlugin.Mail;

namespace TodoPlugin.Outlook;

/// <summary>把 Outlook Web 列表行的 aria / innerText 解析成 MailItem。Alma 与 Edge 共用。</summary>
public static class OutlookRowParser
{
    private static readonly Regex FullDate = new(@"\b(\d{1,2})/(\d{1,2})/(\d{4})\b", RegexOptions.Compiled);
    private static readonly Regex ShortDate = new(@"\b(\d{1,2})/(\d{1,2})\b", RegexOptions.Compiled);
    private static readonly Regex Clock = new(@"\b(\d{1,2}):(\d{2})\b", RegexOptions.Compiled);
    private static readonly Regex DayWord = new(
        @"\b(Mon|Tue|Wed|Thu|Fri|Sat|Sun|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday|周一|周二|周三|周四|周五|周六|周日|星期一|星期二|星期三|星期四|星期五|星期六|星期日)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TitleAccount = new(@"^Mail\s*-\s*(.+?)\s*-\s*Outlook$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<OutlookRow> ParseRows(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<OutlookRow>();

            var rows = new List<OutlookRow>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                var id = element.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;

                rows.Add(new OutlookRow(
                    id,
                    element.TryGetProperty("aria", out var aria) ? aria.GetString() ?? "" : "",
                    element.TryGetProperty("text", out var text) ? text.GetString() ?? "" : ""));
            }

            return rows;
        }
        catch (JsonException)
        {
            return Array.Empty<OutlookRow>();
        }
    }

    public static MailItem? ToMail(OutlookRow row, DateTimeOffset now)
    {
        var parts = SplitRow(row);
        var date = ParseDate(parts.DateText, row.Aria, now);

        // 置顶会话通常是几个月前的旧邮件，不纳入本次日报
        if (row.Aria.Contains("Pinned", StringComparison.OrdinalIgnoreCase)) return null;
        if (date is not null && date < now.AddDays(-14)) return null;

        var subject = parts.Subject.Trim();
        if (subject.Length == 0) subject = ExtractSubjectFromAria(row.Aria);
        if (subject.Length == 0) subject = "(无主题)";

        var body = (parts.Body + "\n\n" + row.Aria).Trim();

        return new MailItem
        {
            Id = row.ConvId,
            Subject = subject,
            From = parts.From,
            Date = date,
            Body = body,
            IsMeeting = row.Aria.StartsWith("Meeting ", StringComparison.OrdinalIgnoreCase)
                        || row.Aria.Contains("Meeting start time", StringComparison.OrdinalIgnoreCase),
            Url = "https://outlook.cloud.microsoft/mail/inbox/id/" + Uri.EscapeDataString(row.ConvId),
            AttachmentCount = row.Aria.Contains("Has attachments", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
        };
    }

    public static string ParseSubject(OutlookRow row) => SplitRow(row).Subject;

    public static string ParseAccountName(string title)
    {
        var match = TitleAccount.Match(title);
        return match.Success ? match.Groups[1].Value.Trim() : "";
    }

    public static bool HasAccountTitle(string title) => TitleAccount.IsMatch(title);

    private static (string From, string Subject, string? DateText, string Body) SplitRow(OutlookRow row)
    {
        var lines = CleanLines(row.Text);

        var index = 0;
        if (lines.Count > 0 && IsInitials(lines[0])) index++;

        var from = lines.ElementAtOrDefault(index) ?? "";
        if (index < lines.Count) index++;

        var subject = lines.ElementAtOrDefault(index) ?? "";
        if (LooksLikeDate(subject)) subject = "";
        else if (index < lines.Count) index++;

        string? dateText = null;
        for (var i = index; i < lines.Count; i++)
        {
            if (!LooksLikeDate(lines[i])) continue;
            dateText = lines[i];
            index = i + 1;
            break;
        }

        var body = string.Join("\n", lines.Skip(index));
        return (from, subject, dateText, body);
    }

    private static List<string> CleanLines(string text) =>
        text.Replace("\r", "")
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .Where(line => !line.Contains('\uFFFD'))
            .Where(line => line.Any(char.IsLetterOrDigit))
            .ToList();

    private static bool IsInitials(string line) =>
        line.Length <= 3 && line.All(character => char.IsUpper(character));

    private static string ExtractSubjectFromAria(string aria)
    {
        // aria 形如：Unread Collapsed Important Alex Taylor; Dana Smith Subject Fri 21:11 preview…
        var value = Regex.Replace(
            aria,
            @"^(?:(?:Unread|Read|Collapsed|Expanded|Pinned|Meeting|Important|Mentioned|Has attachments)\s+)*",
            "",
            RegexOptions.IgnoreCase);

        var cut = Regex.Match(
            value,
            @"\s+(?:(?:Mon|Tue|Wed|Thu|Fri|Sat|Sun|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday|今天|昨天|Yesterday|Today)\s+\d{1,2}:\d{2}|\d{1,2}/\d{1,2}/\d{2,4})\b",
            RegexOptions.IgnoreCase);

        if (cut.Success) value = value[..cut.Index];
        return value.Trim();
    }

    private static bool LooksLikeDate(string value) =>
        FullDate.IsMatch(value)
        || (ShortDate.IsMatch(value) && value.Length <= 12)
        || (Clock.IsMatch(value) && value.Length <= 24 && DayWord.IsMatch(value))
        || value.Equals("Today", StringComparison.OrdinalIgnoreCase)
        || value.Equals("Yesterday", StringComparison.OrdinalIgnoreCase)
        || value is "今天" or "昨天";

    private static DateTimeOffset? ParseDate(string? dateText, string aria, DateTimeOffset now)
    {
        var raw = dateText ?? "";
        var text = (LooksLikeDate(raw) ? raw : raw + " " + aria).Trim();
        var clock = Clock.Match(text);
        var time = clock.Success
            ? new TimeSpan(int.Parse(clock.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(clock.Groups[2].Value, CultureInfo.InvariantCulture), 0)
            : TimeSpan.Zero;

        var full = FullDate.Match(text);
        if (full.Success)
        {
            var date = new DateTime(
                int.Parse(full.Groups[3].Value, CultureInfo.InvariantCulture),
                int.Parse(full.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(full.Groups[2].Value, CultureInfo.InvariantCulture),
                time.Hours, time.Minutes, 0,
                DateTimeKind.Local);
            return new DateTimeOffset(date);
        }

        if (text.Contains("Yesterday", StringComparison.OrdinalIgnoreCase) || text.Contains("昨天", StringComparison.Ordinal))
            return At(now.Date.AddDays(-1), time);

        if (text.Contains("Today", StringComparison.OrdinalIgnoreCase) || text.Contains("今天", StringComparison.Ordinal))
            return At(now.Date, time);

        var shortDate = ShortDate.Match(text);
        if (shortDate.Success)
        {
            var date = new DateTime(
                now.Year,
                int.Parse(shortDate.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(shortDate.Groups[2].Value, CultureInfo.InvariantCulture),
                time.Hours, time.Minutes, 0,
                DateTimeKind.Local);
            var value = new DateTimeOffset(date);
            if (value > now.AddDays(1)) value = value.AddYears(-1);
            return value;
        }

        var day = DayWord.Match(text);
        if (day.Success && TryDayIndex(day.Value, out var target))
        {
            var delta = ((int)now.DayOfWeek - target + 7) % 7;
            var candidate = At(now.Date.AddDays(-delta), time);
            if (delta == 0 && candidate > now) candidate = candidate.AddDays(-7);
            return candidate;
        }

        if (clock.Success)
        {
            var candidate = At(now.Date, time);
            return candidate > now ? candidate.AddDays(-1) : candidate;
        }

        return null;
    }

    private static DateTimeOffset At(DateTime date, TimeSpan time) =>
        new(DateTime.SpecifyKind(date.Date + time, DateTimeKind.Local));

    private static bool TryDayIndex(string token, out int index)
    {
        switch (token.Trim().ToLowerInvariant())
        {
            case "sun" or "sunday" or "周日" or "星期日": index = 0; return true;
            case "mon" or "monday" or "周一" or "星期一": index = 1; return true;
            case "tue" or "tuesday" or "周二" or "星期二": index = 2; return true;
            case "wed" or "wednesday" or "周三" or "星期三": index = 3; return true;
            case "thu" or "thursday" or "周四" or "星期四": index = 4; return true;
            case "fri" or "friday" or "周五" or "星期五": index = 5; return true;
            case "sat" or "saturday" or "周六" or "星期六": index = 6; return true;
            default: index = -1; return false;
        }
    }
}
