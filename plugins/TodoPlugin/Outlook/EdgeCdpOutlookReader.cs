using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using TodoPlugin.Workspace;

namespace TodoPlugin.Outlook;

/// <summary>
/// 不依赖 Alma 的 Outlook Web 读取通道：用 Microsoft Edge 的独立配置目录 + CDP。
/// 首次运行会弹出 Edge 窗口，用户登录一次 Outlook 后配置目录会保留登录态。
/// </summary>
public sealed class EdgeCdpOutlookReader : IOutlookReader
{
    private const string InboxUrl = "https://outlook.cloud.microsoft/mail/inbox/";
    private const string SentUrl = "https://outlook.cloud.microsoft/mail/sentitems";
    private const int DebugPort = 9333;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    public async Task<OutlookReadResult> ReadAsync(
        DateTimeOffset now,
        int maxMails,
        CancellationToken cancellationToken)
    {
        var edge = FindEdge();
        if (edge is null) return OutlookReadResult.Unavailable("未找到 Microsoft Edge");

        var profile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "yopet", "edge-outlook");
        Directory.CreateDirectory(profile);

        Process? launched = null;
        if (!await IsPortOpenAsync(DebugPort, cancellationToken))
        {
            launched = StartEdge(edge, profile);
            if (launched is null) return OutlookReadResult.Unavailable("无法启动 Microsoft Edge");
        }

        CdpClient? cdp = null;
        var keepOpen = false;

        try
        {
            var target = await WaitForTargetAsync(DebugPort, cancellationToken);
            if (target is null) return OutlookReadResult.Unavailable("Edge 没有打开 Outlook 页面");

            cdp = new CdpClient(target);
            await cdp.ConnectAsync(cancellationToken);

            var page = await ReadPageInfoAsync(cdp, cancellationToken);
            if (page is null) return OutlookReadResult.Unavailable("Edge 页面没有返回信息");

            if (IsLoginPage(page.Value.Url, page.Value.Title))
            {
                keepOpen = true;
                return OutlookReadResult.Unavailable("请在弹出的 Edge 窗口登录 Outlook，登录后重试");
            }

            await cdp.NavigateAsync(InboxUrl, cancellationToken);
            page = await ReadPageInfoAsync(cdp, cancellationToken);
            if (page is null) return OutlookReadResult.Unavailable("Outlook 页面没有加载完成");

            var body = await cdp.EvalAsync("document.body.innerText.slice(0,500)", cancellationToken);
            if (IsLoginPage(page.Value.Url, page.Value.Title, body.Value))
            {
                keepOpen = true;
                return OutlookReadResult.Unavailable("请在弹出的 Edge 窗口登录 Outlook，登录后重试");
            }

            var inbox = await ReadRowsAsync(cdp, cancellationToken);
            if (inbox.Error is not null) return OutlookReadResult.Unavailable(inbox.Error);
            if (inbox.Rows.Count == 0)
            {
                var snippet = (body.Value ?? "").Replace('\n', ' ').Trim();
                if (snippet.Length > 160) snippet = snippet[..160] + "…";
                return OutlookReadResult.Unavailable(
                    $"Edge 没有读到 Outlook 邮件（{page.Value.Url} / {page.Value.Title} / {snippet}）");
            }

            IReadOnlyList<OutlookRow> sent = Array.Empty<OutlookRow>();
            await cdp.NavigateAsync(SentUrl, cancellationToken);
            var sentRows = await ReadRowsAsync(cdp, cancellationToken);
            if (sentRows.Error is null) sent = sentRows.Rows;

            await cdp.NavigateAsync(InboxUrl, cancellationToken);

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
                AccountName = OutlookRowParser.ParseAccountName(page.Value.Title),
                Mails = mails,
                SentSubjects = sentSubjects,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OutlookReadResult.Unavailable("Edge 读取 Outlook 失败：" + ex.Message);
        }
        finally
        {
            if (cdp is not null)
            {
                if (!keepOpen)
                {
                    try
                    {
                        await cdp.CloseBrowserAsync(CancellationToken.None);
                    }
                    catch (Exception)
                    {
                        // ignored
                    }
                }

                await cdp.DisposeAsync();
            }

            if (!keepOpen && launched is { HasExited: false })
            {
                try
                {
                    launched.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // ignored
                }
            }

            launched?.Dispose();
        }
    }

    /// <summary>
    /// 通过 Edge CDP 打开 Outlook Web 撰写页并尝试点击「发送」。
    /// 浏览器/Edge 不可用时返回 null（上层可回退到 mailto）；找到页面但找不到发送按钮时保留草稿页让用户手动发送。
    /// </summary>
    public async Task<SendMailResult?> TrySendComposeAsync(string composeUrl, CancellationToken cancellationToken)
    {
        var edge = FindEdge();
        if (edge is null) return null;

        var profile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "yopet", "edge-outlook");
        Directory.CreateDirectory(profile);

        Process? launched = null;
        if (!await IsPortOpenAsync(DebugPort, cancellationToken))
        {
            launched = StartEdge(edge, profile);
            if (launched is null) return null;
        }

        CdpClient? cdp = null;
        var keepOpen = false;

        try
        {
            var target = await WaitForTargetAsync(DebugPort, cancellationToken);
            if (target is null) return null;

            cdp = new CdpClient(target);
            await cdp.ConnectAsync(cancellationToken);

            var page = await ReadPageInfoAsync(cdp, cancellationToken);
            if (page is null)
            {
                keepOpen = true;
                return SendMailResult.Failed("Edge 页面没有返回信息");
            }

            if (IsLoginPage(page.Value.Url, page.Value.Title))
            {
                // 未登录：交给 mailto 回退，不在这里直接失败
                return null;
            }

            await cdp.NavigateAsync(composeUrl, cancellationToken);

            var clicked = false;
            var sawCompose = false;
            for (var attempt = 0; attempt < 15; attempt++)
            {
                await Task.Delay(attempt == 0 ? 1500 : 1000, cancellationToken);
                var probe = await cdp.EvalAsync(OutlookDomScripts.ClickSend, cancellationToken);
                var text = (probe.Value ?? "").Trim();
                if (text.StartsWith("clicked", StringComparison.Ordinal))
                {
                    clicked = true;
                    break;
                }
                if (text == "login") return null;
                if (text.StartsWith("waiting:", StringComparison.Ordinal)
                    && int.TryParse(text["waiting:".Length..], out var editors)
                    && editors > 0)
                    sawCompose = true;
            }

            if (clicked)
            {
                await Task.Delay(1800, cancellationToken);
                return SendMailResult.Ok("已通过 Outlook Web（Edge）发送");
            }

            if (sawCompose)
            {
                keepOpen = true;
                return SendMailResult.Draft("已在 Outlook Web（Edge）打开邮件草稿，请确认内容后手动点击发送");
            }

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            keepOpen = true;
            throw;
        }
        catch (Exception ex)
        {
            keepOpen = true;
            return SendMailResult.Failed("Edge 发送失败：" + ex.Message);
        }
        finally
        {
            if (cdp is not null)
            {
                if (!keepOpen)
                {
                    try { await cdp.CloseBrowserAsync(CancellationToken.None); } catch (Exception) { }
                }
                await cdp.DisposeAsync();
            }

            if (!keepOpen && launched is { HasExited: false })
            {
                try { launched.Kill(entireProcessTree: true); } catch (Exception) { }
            }
            launched?.Dispose();
        }
    }

    private static async Task<(IReadOnlyList<OutlookRow> Rows, string? Error)> ReadRowsAsync(
        CdpClient cdp,
        CancellationToken ct)
    {
        var merged = new Dictionary<string, OutlookRow>(StringComparer.Ordinal);

        // Outlook 首次加载较慢：多等几轮，直到出现列表行
        for (var round = 0; round < 6; round++)
        {
            var raw = await cdp.EvalAsync(OutlookDomScripts.Rows, ct);
            if (raw.Error is not null) return (Array.Empty<OutlookRow>(), raw.Error);

            foreach (var row in OutlookRowParser.ParseRows(raw.Value ?? ""))
                merged[row.ConvId] = row;

            if (merged.Count > 0 && round >= 1) break;

            var scrolled = await cdp.EvalAsync(OutlookDomScripts.Scroll, ct);
            if (scrolled.Error is not null && round >= 2) break;

            await Task.Delay(1500, ct);
        }

        return (merged.Values.ToList(), null);
    }

    private static async Task<(string Url, string Title)?> ReadPageInfoAsync(CdpClient cdp, CancellationToken ct)
    {
        var raw = await cdp.EvalAsync("JSON.stringify({url:location.href,title:document.title})", ct);
        if (raw.Error is not null || string.IsNullOrWhiteSpace(raw.Value)) return null;

        try
        {
            using var document = JsonDocument.Parse(raw.Value);
            return (
                document.RootElement.TryGetProperty("url", out var url) ? url.GetString() ?? "" : "",
                document.RootElement.TryGetProperty("title", out var title) ? title.GetString() ?? "" : "");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsLoginPage(string url, string title, string? body = null) =>
        url.Contains("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase)
        || url.Contains("login.live.com", StringComparison.OrdinalIgnoreCase)
        || title.Contains("Sign in", StringComparison.OrdinalIgnoreCase)
        || (body?.Contains("Sign in", StringComparison.OrdinalIgnoreCase) ?? false)
        || (body?.Contains("登录", StringComparison.Ordinal) ?? false)
        || (body?.Contains("Pick an account", StringComparison.OrdinalIgnoreCase) ?? false);

    private static async Task<bool> IsPortOpenAsync(int port, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(400));
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async Task<string?> WaitForTargetAsync(int port, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                var json = await Http.GetStringAsync($"http://127.0.0.1:{port}/json/list", ct);
                using var document = JsonDocument.Parse(json);
                foreach (var element in document.RootElement.EnumerateArray())
                {
                    if (!element.TryGetProperty("webSocketDebuggerUrl", out var ws)) continue;
                    if (!element.TryGetProperty("type", out var type) || type.GetString() != "page") continue;

                    var url = element.TryGetProperty("url", out var urlElement) ? urlElement.GetString() ?? "" : "";
                    if (url.Contains("outlook.cloud.microsoft", StringComparison.OrdinalIgnoreCase)
                        || url.Contains("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase)
                        || url.Contains("login.live.com", StringComparison.OrdinalIgnoreCase))
                    {
                        return ws.GetString();
                    }
                }
            }
            catch (Exception)
            {
                // Edge 还没准备好
            }

            await Task.Delay(500, ct);
        }

        return null;
    }

    private static Process? StartEdge(string edge, string profile)
    {
        var startInfo = new ProcessStartInfo(edge)
        {
            UseShellExecute = false,
        };

        startInfo.ArgumentList.Add($"--remote-debugging-port={DebugPort}");
        startInfo.ArgumentList.Add($"--user-data-dir={profile}");
        startInfo.ArgumentList.Add("--no-first-run");
        startInfo.ArgumentList.Add("--no-default-browser-check");
        startInfo.ArgumentList.Add("--disable-search-engine-choice-screen");
        startInfo.ArgumentList.Add(InboxUrl);

        try
        {
            return Process.Start(startInfo);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? FindEdge()
    {
        if (!OperatingSystem.IsWindows()) return null;

        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Edge", "Application", "msedge.exe"),
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe");
            var path = key?.GetValue(null) as string;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
        }
        catch (Exception)
        {
            // ignored
        }

        return null;
    }

    private sealed class CdpClient : IAsyncDisposable
    {
        private readonly ClientWebSocket _socket = new();
        private int _nextId;

        public CdpClient(string webSocketUrl)
        {
            WebSocketUrl = webSocketUrl;
        }

        private string WebSocketUrl { get; }

        public async Task ConnectAsync(CancellationToken ct)
        {
            await _socket.ConnectAsync(new Uri(WebSocketUrl), ct);
        }

        public async Task NavigateAsync(string url, CancellationToken ct)
        {
            await SendAsync("Page.navigate", new { url }, ct);
            await Task.Delay(3500, ct);
        }

        public async Task<(string? Value, string? Error)> EvalAsync(string expression, CancellationToken ct)
        {
            var response = await SendAsync("Runtime.evaluate", new
            {
                expression,
                returnByValue = true,
                awaitPromise = true,
                userGesture = true,
            }, ct);

            if (response.TryGetProperty("exceptionDetails", out var exception))
            {
                return (null, exception.ToString());
            }

            if (response.TryGetProperty("result", out var value)
                && value.TryGetProperty("value", out var payload))
            {
                return payload.ValueKind == JsonValueKind.String
                    ? (payload.GetString(), null)
                    : (payload.ToString(), null);
            }

            return (null, "CDP 没有返回结果");
        }

        public async Task CloseBrowserAsync(CancellationToken ct)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await SendAsync("Browser.close", new { }, timeout.Token);
            }
            catch (Exception)
            {
                // 连接可能先被浏览器关闭
            }
        }

        private async Task<JsonElement> SendAsync(string method, object parameters, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _nextId);
            var payload = JsonSerializer.Serialize(new { id, method, @params = parameters });
            var bytes = Encoding.UTF8.GetBytes(payload);

            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct);

            while (true)
            {
                var message = await ReceiveAsync(ct);
                using var document = JsonDocument.Parse(message);
                if (!document.RootElement.TryGetProperty("id", out var responseId)
                    || responseId.GetInt32() != id)
                {
                    continue;
                }

                if (document.RootElement.TryGetProperty("error", out var error))
                    throw new InvalidOperationException(error.ToString());

                return document.RootElement.TryGetProperty("result", out var result)
                    ? result.Clone()
                    : JsonSerializer.SerializeToElement(new { });
            }
        }

        private async Task<string> ReceiveAsync(CancellationToken ct)
        {
            var buffer = new byte[8192];
            using var stream = new MemoryStream();

            while (true)
            {
                var result = await _socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                    throw new InvalidOperationException("CDP 连接已关闭");

                stream.Write(buffer, 0, result.Count);
                if (result.EndOfMessage) break;
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_socket.State == WebSocketState.Open)
                    await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
            }
            catch (Exception)
            {
                // ignored
            }

            _socket.Dispose();
        }
    }
}
