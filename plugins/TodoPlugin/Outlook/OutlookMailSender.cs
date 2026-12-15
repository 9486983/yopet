using System.Diagnostics;
using System.Text;
using TodoPlugin.Workspace;

namespace TodoPlugin.Outlook;

/// <summary>
/// 发送处理汇报邮件。按可用性依次尝试：
/// 1) Alma 内置浏览器（alma iab）打开 Outlook Web 撰写页并点击发送；
/// 2) Edge 独立配置目录 + CDP（与 Outlook 读取同一条通道）；
/// 3) 系统默认邮件客户端（mailto 草稿）。
/// Outlook 里找不到发送按钮时不会强行伪造成功，而是保留草稿让用户手动点一下发送。
/// </summary>
public sealed class OutlookMailSender
{
    public const string ComposeBaseUrl = "https://outlook.cloud.microsoft/mail/deeplink/compose";

    private readonly EdgeCdpOutlookReader _edge = new();

    public static string BuildComposeUrl(ReportEmail email)
    {
        var parts = new List<string>();
        if (email.To.Count > 0) parts.Add("to=" + Uri.EscapeDataString(string.Join(";", email.To)));
        if (email.Cc.Count > 0) parts.Add("cc=" + Uri.EscapeDataString(string.Join(";", email.Cc)));
        parts.Add("subject=" + Uri.EscapeDataString(Truncate(email.Subject, 200)));
        parts.Add("body=" + Uri.EscapeDataString(Truncate(email.PlainBody, 6000)));
        return ComposeBaseUrl + "?" + string.Join("&", parts);
    }

    public static string BuildMailtoUri(ReportEmail email)
    {
        var builder = new StringBuilder("mailto:");
        builder.Append(string.Join(";", email.To));
        var query = new List<string>();
        if (email.Cc.Count > 0) query.Add("cc=" + Uri.EscapeDataString(string.Join(";", email.Cc)));
        query.Add("subject=" + Uri.EscapeDataString(email.Subject));
        query.Add("body=" + Uri.EscapeDataString(Truncate(email.PlainBody, 3500)));
        return builder.Append('?').Append(string.Join("&", query)).ToString();
    }

    public async Task<SendMailResult> SendAsync(ReportEmail email, CancellationToken cancellationToken = default)
    {
        if (email.To.Count == 0)
            return SendMailResult.Failed("没有收件人");

        var composeUrl = BuildComposeUrl(email);

        // 1) Alma 内置浏览器
        var almaResult = await TrySendViaAlmaAsync(composeUrl, email, cancellationToken);
        if (almaResult is not null) return almaResult;

        cancellationToken.ThrowIfCancellationRequested();

        // 2) Edge CDP
        try
        {
            var edgeResult = await _edge.TrySendComposeAsync(composeUrl, cancellationToken);
            if (edgeResult is not null) return edgeResult;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // 回退到系统邮件客户端
        }

        // 3) 系统默认邮件客户端
        try
        {
            Process.Start(new ProcessStartInfo(BuildMailtoUri(email)) { UseShellExecute = true });
            return SendMailResult.Draft("已打开系统默认邮件客户端（草稿），请确认内容后点击发送");
        }
        catch (Exception ex)
        {
            return SendMailResult.Failed("无法发送邮件：" + ex.Message);
        }
    }

    private static async Task<SendMailResult?> TrySendViaAlmaAsync(
        string composeUrl,
        ReportEmail email,
        CancellationToken cancellationToken)
    {
        var gotoResult = await AlmaCli.RunAsync(new[] { "iab", "goto", composeUrl }, 90, cancellationToken);
        if (!gotoResult.Success) return null; // 没有可用的 Alma 浏览器 → 交给 Edge / mailto

        var sawCompose = false;
        for (var attempt = 0; attempt < 15; attempt++)
        {
            await Task.Delay(attempt == 0 ? 1500 : 1000, cancellationToken);
            var probe = await AlmaCli.EvalAsync(OutlookDomScripts.ClickSend, cancellationToken);
            if (probe.Error is not null) return null;

            var value = (probe.Value ?? "").Trim();
            if (value.StartsWith("clicked", StringComparison.Ordinal))
            {
                await Task.Delay(1800, cancellationToken);
                return SendMailResult.Ok("已通过 Outlook Web 发送给 " + string.Join("、", email.To));
            }

            // Alma 浏览器未登录：继续尝试 Edge / 系统邮件客户端，不在这里直接失败
            if (value == "login") return null;

            if (value.StartsWith("waiting:", StringComparison.Ordinal)
                && int.TryParse(value["waiting:".Length..], out var editors)
                && editors > 0)
                sawCompose = true;
        }

        if (sawCompose)
            return SendMailResult.Draft("已在 Outlook Web 打开邮件草稿，请确认内容后手动点击发送");

        // 撰写页没有加载出来（可能遇到了未知的登录/跳转页）：交给下一条通道
        return null;
    }

    private static string Truncate(string? value, int max)
    {
        var text = value ?? "";
        return text.Length <= max ? text : text[..max];
    }
}
