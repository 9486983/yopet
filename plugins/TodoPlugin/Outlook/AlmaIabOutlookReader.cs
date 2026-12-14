using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TodoPlugin.Mail;

namespace TodoPlugin.Outlook;

/// <summary>
/// 通过 Alma 的内置浏览器（iab）读取已登录的 Outlook Web。
/// 只复用登录态，不碰账号密码；其他用户没有 Alma 时会返回明确的不可用原因。
/// </summary>
public sealed class AlmaIabOutlookReader : IOutlookReader, IOutlookBodyReader
{
    private const string InboxUrl = "https://outlook.cloud.microsoft/mail/inbox/";
    private const string SentUrl = "https://outlook.cloud.microsoft/mail/sentitems";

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
            .Select(row => OutlookRowParser.ToMail(row, now))
            .Where(mail => mail is not null)
            .Select(mail => mail!)
            .GroupBy(mail => mail.ThreadKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(mail => mail.Date ?? DateTimeOffset.MinValue).First())
            .OrderByDescending(mail => mail.Date ?? DateTimeOffset.MinValue)
            .Take(Math.Clamp(maxMails, 1, 200))
            .ToList();

        var sentSubjects = sent
            .Select(OutlookRowParser.ParseSubject)
            .Where(subject => !string.IsNullOrWhiteSpace(subject))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(60)
            .ToList();

        return new OutlookReadResult
        {
            Available = true,
            AccountName = OutlookRowParser.ParseAccountName(info.Title),
            Mails = mails,
            SentSubjects = sentSubjects,
        };
    }

    public async Task<string?> ReadBodyAsync(TodoPlugin.Mail.MailItem mail, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(mail.Url)) return null;

        var page = await GotoAsync(mail.Url, cancellationToken);
        if (page.Url is null) return null;

        await Task.Delay(900, cancellationToken);
        var body = await EvalAsync(OutlookDomScripts.BodyText, cancellationToken);
        await GotoAsync(InboxUrl, cancellationToken);
        return body.Error is null ? body.Value : null;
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
        var title = OutlookRowParser.HasAccountTitle(info.Value.Title)
            ? info.Value.Title
            : (string.IsNullOrWhiteSpace(documentTitle.Value) ? info.Value.Title : documentTitle.Value);
        return (info.Value.Url, title, null);
    }

    private static async Task<(IReadOnlyList<OutlookRow> Rows, string? Error)> ReadRowsAsync(CancellationToken ct)
    {
        var merged = new Dictionary<string, OutlookRow>(StringComparer.Ordinal);

        for (var page = 0; page < 4; page++)
        {
            var raw = await EvalAsync(OutlookDomScripts.Rows, ct);
            if (raw.Error is not null) return (Array.Empty<OutlookRow>(), raw.Error);

            foreach (var row in OutlookRowParser.ParseRows(raw.Value ?? ""))
                merged[row.ConvId] = row;

            if (page == 3) break;

            var scrolled = await EvalAsync(OutlookDomScripts.Scroll, ct);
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

    private sealed record AlmaResult(bool Success, string StdOut, string StdErr, string? Error);
}
