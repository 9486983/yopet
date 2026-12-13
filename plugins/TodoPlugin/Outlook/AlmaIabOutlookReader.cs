using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TodoPlugin.Mail;

namespace TodoPlugin.Outlook;

/// <summary>
/// 通过 Alma 的内置浏览器（iab）读取已登录的 Outlook Web。
/// 只复用登录态，不碰账号密码；其他用户没有 Alma 时会返回明确的不可用原因。
/// </summary>
public sealed class AlmaIabOutlookReader
{
    private const string InboxUrl = "https://outlook.cloud.microsoft/mail/inbox/";
    private const string SentUrl = "https://outlook.cloud.microsoft/mail/sentitems";

    private const string RowScript =
        """
        (() => {
          const rows = [...document.querySelectorAll('[role="option"][data-convid]')];
          return JSON.stringify(rows.map(r => ({
            id: r.getAttribute('data-convid'),
            aria: r.getAttribute('aria-label') || '',
            text: r.innerText || ''
          })));
        })()
        """;

    private const string ScrollScript =
        """
        (() => {
          const rows = [...document.querySelectorAll('[role="option"][data-convid]')];
          if (!rows.length) return '0';
          let el = rows[rows.length - 1].parentElement;
          while (el && el.scrollHeight <= el.clientHeight + 2) el = el.parentElement;
          if (el) el.scrollBy(0, 900);
          return String(rows.length);
        })()
        """;

    private static readonly Regex FullDate = new(@"\b(\d{1,2})/(\d{1,2})/(\d{4})\b", RegexOptions.Compiled);
    private static readonly Regex ShortDate = new(@"\b(\d{1,2})/(\d{1,2})\b", RegexOptions.Compiled);
    private static readonly Regex Clock = new(@"\b(\d{1,2}):(\d{2})\b", RegexOptions.Compiled);
    private static readonly Regex DayWord = new(
        @"\b(Mon|Tue|Wed|Thu|Fri|Sat|Sun|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday|周一|周二|周三|周四|周五|周六|周日|星期一|星期二|星期三|星期四|星期五|星期六|星期日)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TitleAccount = new(@"^Mail\s*-\s*(.+?)\s*-\s*Outlook$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<OutlookReadResult> ReadAsync(
        DateTimeOffset now,
        int maxMails,
        CancellationToken cancellationToken)
    {
        var info = await EnsureOpenAsync(cancellationToken);
        if (info.Error is not null)
            return OutlookReadResult.Unavailable(info.Error);

        // 不管用户上次停在哪个文件夹，先回到收件箱再读
        var inboxPage = await GotoAsync(InboxUrl, cancellationToken);
        if (inboxPage.Error is not null)
            return OutlookReadResult.Unavailable(inboxPage.Error);

        var inbox = await ReadRowsAsync(cancellationToken);
        if (inbox.Error is not null)
            return OutlookReadResult.Unavailable(inbox.Error);

        IReadOnlyList<OutlookRow> sent = Array.Empty<OutlookRow>();
        var sentPage = await GotoAsync(SentUrl, cancellationToken);
        if (sentPage.Error is null)
        {
            var sentRows = await ReadRowsAsync(cancellationToken);
            if (sentRows.Error is null) sent = sentRows.Rows;
        }

        // 阅读完已发送后回收件箱，恢复用户原来的视图
        await GotoAsync(InboxUrl, cancellationToken);

        var mails = inbox.Rows
            .Select(row => ToMail(row, now))
            .Where(mail => mail is not null)
            .Select(mail => mail!)
            .GroupBy(mail => mail.ThreadKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(mail => mail.Date ?? DateTimeOffset.MinValue).First())
            .OrderByDescending(mail => mail.Date ?? DateTimeOffset.MinValue)
            .Take(Math.Clamp(maxMails, 1, 200))
            .ToList();

        var sentSubjects = sent
            .Select(ParseSubject)
            .Where(subject => !string.IsNullOrWhiteSpace(subject))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(60)
            .ToList();

        return new OutlookReadResult
        {
            Available = true,
            AccountName = ParseAccountName(info.Title),
            Mails = mails,
            SentSubjects = sentSubjects,
        };
    }

    private static async Task<(string Url, string Title, string? Error)> EnsureOpenAsync(CancellationToken ct)
    {
        var info = await InfoAsync(ct);
        if (info is null)
        {
            var opened = await RunAlmaAsync(new[] { "iab", "goto", InboxUrl }, 90, ct);
            if (!opened.Success) return ("", "", opened.Error ?? "无法打开 Alma 内置浏览器");

            await Task.Delay(4000, ct);
            info = await InfoAsync(ct);
        }

        if (info is null) return ("", "", "Alma 内置浏览器没有返回页面信息");

        if (IsLoginPage(info.Value.Url, info.Value.Title))
            return ("", "", "Outlook 登录态失效，请先在 Alma 侧边浏览器登录一次");

        if (!info.Value.Url.Contains("outlook.cloud.microsoft", StringComparison.OrdinalIgnoreCase))
        {
            var navigated = await RunAlmaAsync(new[] { "iab", "goto", InboxUrl }, 90, ct);
            if (!navigated.Success) return ("", "", navigated.Error ?? "无法打开 Outlook");

            await Task.Delay(4000, ct);
            info = await InfoAsync(ct);
            if (info is null) return ("", "", "Outlook 页面没有加载完成");
            if (IsLoginPage(info.Value.Url, info.Value.Title))
                return ("", "", "Outlook 登录态失效，请先在 Alma 侧边浏览器登录一次");
        }

        var documentTitle = await EvalAsync("document.title", ct);
        var title = TitleAccount.IsMatch(info.Value.Title)
            ? info.Value.Title
            : (string.IsNullOrWhiteSpace(documentTitle.Value) ? info.Value.Title : documentTitle.Value);
        return (info.Value.Url, title, null);
    }

    private static async Task<(IReadOnlyList<OutlookRow> Rows, string? Error)> ReadRowsAsync(CancellationToken ct)
    {
        var merged = new Dictionary<string, OutlookRow>(StringComparer.Ordinal);

        for (var page = 0; page < 4; page++)
        {
            var raw = await EvalAsync(RowScript, ct);
            if (raw.Error is not null) return (Array.Empty<OutlookRow>(), raw.Error);

            foreach (var row in ParseRows(raw.Value ?? ""))
                merged[row.ConvId] = row;

            if (page == 3) break;

            var scrolled = await EvalAsync(ScrollScript, ct);
            if (scrolled.Error is not null) break;

            await Task.Delay(700, ct);
        }

        return (merged.Values.ToList(), null);
    }

    private static async Task<(string? Value, string? Error)> EvalAsync(string script, CancellationToken ct)
    {
        var result = await RunAlmaAsync(new[] { "iab", "eval", script }, 45, ct);
        if (!result.Success) return (null, result.Error ?? "Alma iab eval 失败");

        var output = result.StdOut.Trim();
        if (output.Length == 0) return ("", null);

        // 有些版本会把 JS 字符串结果再包一层 JSON 引号
        if (output.Length >= 2 && output[0] == '"' && output[^1] == '"')
        {
            try
            {
                output = JsonSerializer.Deserialize<string>(output) ?? output;
            }
            catch (JsonException)
            {
                // 保留原始输出
            }
        }

        return (output, null);
    }

    private static IReadOnlyList<OutlookRow> ParseRows(string json)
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

    private static MailItem? ToMail(OutlookRow row, DateTimeOffset now)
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
            Url = "https://outlook.cloud.microsoft/mail/inbox/id/" + Uri.EscapeDataString(row.ConvId),
            AttachmentCount = row.Aria.Contains("Has attachments", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
        };
    }

    private static string ParseSubject(OutlookRow row) => SplitRow(row).Subject;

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
        // aria 形如：Unread Collapsed Important Tina Willis; Emma Shi Subject Fri 21:11 preview…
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

    private static string ParseAccountName(string title)
    {
        var match = TitleAccount.Match(title);
        return match.Success ? match.Groups[1].Value.Trim() : "";
    }

    private static bool IsLoginPage(string url, string title) =>
        url.Contains("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase)
        || url.Contains("login.live.com", StringComparison.OrdinalIgnoreCase)
        || title.Contains("Sign in", StringComparison.OrdinalIgnoreCase);

    private static async Task<(string Url, string Title)?> InfoAsync(CancellationToken ct)
    {
        var result = await RunAlmaAsync(new[] { "iab", "info" }, 20, ct);
        if (!result.Success) return null;

        try
        {
            using var document = JsonDocument.Parse(result.StdOut);
            var url = document.RootElement.TryGetProperty("url", out var urlElement)
                ? urlElement.GetString() ?? ""
                : "";
            var title = document.RootElement.TryGetProperty("title", out var titleElement)
                ? titleElement.GetString() ?? ""
                : "";
            return (url, title);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<(string? Url, string? Error)> GotoAsync(string url, CancellationToken ct)
    {
        var result = await RunAlmaAsync(new[] { "iab", "goto", url }, 90, ct);
        if (!result.Success) return (null, result.Error ?? "Alma iab goto 失败");

        await Task.Delay(3500, ct);
        var info = await InfoAsync(ct);
        if (info is null) return (null, "Alma 内置浏览器没有返回页面信息");

        if (IsLoginPage(info.Value.Url, info.Value.Title))
            return (null, "Outlook 登录态失效，请先在 Alma 侧边浏览器登录一次");

        return (info.Value.Url, null);
    }

    private static async Task<AlmaResult> RunAlmaAsync(
        IReadOnlyList<string> args,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var (fileName, prefix) = ResolveAlmaCommand();
        if (fileName.Length == 0)
            return new AlmaResult(false, "", "", "未找到 Alma 命令行");

        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in prefix) startInfo.ArgumentList.Add(arg);
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            return new AlmaResult(false, "", "", "未找到 Alma 命令行：" + ex.Message);
        }

        if (process is null) return new AlmaResult(false, "", "", "无法启动 Alma 命令行");

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 10, 180)));

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // ignored
                }

                return new AlmaResult(false, "", "", "Alma 命令超时");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            return process.ExitCode == 0
                ? new AlmaResult(true, stdout, stderr, null)
                : new AlmaResult(false, stdout, stderr, Shorten(stderr.Length > 0 ? stderr : stdout));
        }
    }

    /// <summary>
    /// alma 在 Windows 上是 .cmd 包装器；ProcessStartInfo 不能直接执行 .cmd。
    /// 解析包装器里的 bun.exe + cli 脚本，直接启动真实进程。
    /// </summary>
    private static (string FileName, List<string> Prefix) ResolveAlmaCommand()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var cmd = Path.Combine(directory.Trim(), "alma.cmd");
                if (File.Exists(cmd))
                {
                    var matches = Regex.Matches(File.ReadAllText(cmd), "\"([^\"]+)\"");
                    if (matches.Count >= 2)
                    {
                        var exe = matches[0].Groups[1].Value;
                        var script = matches[1].Groups[1].Value;
                        if (File.Exists(exe) && File.Exists(script))
                            return (exe, new List<string> { script });
                    }
                }

                var direct = Path.Combine(directory.Trim(), "alma.exe");
                if (File.Exists(direct)) return (direct, new List<string>());
            }
            catch (Exception)
            {
                // PATH 里的坏条目直接跳过
            }
        }

        var bun = @"D:\Software\AI\Alma\alma-server\resources\bun\bun.exe";
        var cli = @"D:\Software\AI\Alma\alma-server\resources\cli\alma";
        if (File.Exists(bun) && File.Exists(cli)) return (bun, new List<string> { cli });

        return ("", new List<string>());
    }

    private static string Shorten(string text)
    {
        var value = text.Trim();
        return value.Length <= 240 ? value : value[..240] + "…";
    }

    private sealed record OutlookRow(string ConvId, string Aria, string Text);

    private sealed record AlmaResult(bool Success, string StdOut, string StdErr, string? Error);
}
