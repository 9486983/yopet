using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace TodoPlugin.Devops;

/// <summary>
/// Azure DevOps 认证。优先级：
/// 1) 配置 / 环境变量里的 PAT（Basic）；
/// 2) 本机 az CLI 的登录凭据换取 Azure DevOps 访问令牌（Bearer），不落盘任何密钥。
/// </summary>
public static class DevopsAuth
{
    /// <summary>Azure DevOps 的 Entra ID 资源 ID（公开固定值）。</summary>
    public const string DevopsResource = "499b84ac-1321-427f-aa17-267ca6975798";

    private static readonly SemaphoreSlim AzGate = new(1, 1);
    private static (string Token, DateTimeOffset ExpiresAt, string Email)? _azCache;

    public static string NormalizePat(string? raw)
    {
        var pat = (raw ?? "").Trim();
        if (pat.Length == 0) return "";

        var lower = pat.ToLowerInvariant();
        if (lower.StartsWith("bearer ", StringComparison.Ordinal))
            throw new DevopsException("检测到的是浏览器会话令牌（Bearer），不是 PAT。请改用 az login 或创建 Personal Access Token。");

        if (lower.StartsWith("basic ", StringComparison.Ordinal))
        {
            try
            {
                var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(pat[6..].Trim()));
                return decoded.StartsWith(':') ? decoded[1..] : decoded;
            }
            catch (FormatException)
            {
                return pat[6..].Trim();
            }
        }

        return pat;
    }

    public static async Task<string> GetAuthorizationHeaderAsync(
        DevopsSettings settings,
        CancellationToken cancellationToken = default)
    {
        var pat = NormalizePat(settings.Pat);
        if (pat.Length == 0)
            pat = NormalizePat(Environment.GetEnvironmentVariable("YOPET_DEVOPS_PAT"));
        if (pat.Length == 0)
            pat = NormalizePat(Environment.GetEnvironmentVariable("AZURE_DEVOPS_EXT_PAT"));

        if (pat.Length > 0)
            return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + pat));

        var (token, _, _) = await GetAzCliTokenAsync(cancellationToken);
        return "Bearer " + token;
    }

    /// <summary>取 az CLI 的 Azure DevOps 访问令牌（缓存到过期前 5 分钟）。</summary>
    public static async Task<(string Token, DateTimeOffset ExpiresAt, string Email)> GetAzCliTokenAsync(
        CancellationToken cancellationToken = default)
    {
        if (_azCache is { } cached && DateTimeOffset.UtcNow < cached.ExpiresAt.AddMinutes(-5))
            return cached;

        await AzGate.WaitAsync(cancellationToken);
        try
        {
            if (_azCache is { } again && DateTimeOffset.UtcNow < again.ExpiresAt.AddMinutes(-5))
                return again;

            var (output, error) = await RunAsync(
                "az account get-access-token --resource " + DevopsResource + " --query accessToken -o tsv",
                cancellationToken);

            var token = output.Trim();
            if (token.Length == 0 || token.Contains('\n'))
            {
                throw new DevopsException(
                    "Azure DevOps 未授权：请在本机执行 az login 登录，或在配置中设置 todo_devops_pat（也可设置环境变量 YOPET_DEVOPS_PAT）。" +
                    (error.Length > 0 ? "（" + FirstLine(error) + "）" : ""));
            }

            // 令牌有效期通常到 ExpiresOn；简单起见按 50 分钟缓存，仅在到期前刷新
            var expiresAt = DateTimeOffset.UtcNow.AddMinutes(50);
            var email = "";
            try
            {
                var (account, _) = await RunAsync("az account show --query user.name -o tsv", cancellationToken);
                email = account.Trim();
            }
            catch (Exception)
            {
                // 取不到邮箱不影响同步
            }

            _azCache = (token, expiresAt, email);
            return _azCache.Value;
        }
        finally
        {
            AzGate.Release();
        }
    }

    public static async Task<string> TryGetAzEmailAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var (_, _, email) = await GetAzCliTokenAsync(cancellationToken);
            return email;
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>测试用：清空缓存的 az 令牌。</summary>
    public static void ResetCache()
    {
        _azCache = null;
    }

    private static async Task<(string StdOut, string StdErr)> RunAsync(string arguments, CancellationToken cancellationToken)
    {
        var (fileName, prefix) = ResolveAzCommand();
        var info = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = prefix + arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        try
        {
            using var process = Process.Start(info)
                ?? throw new DevopsException("无法启动 az CLI");

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                throw new DevopsException("调用 az CLI 超时，请检查网络或改用 PAT。");
            }

            return (await stdoutTask, await stderrTask);
        }
        catch (DevopsException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new DevopsException("未找到 az CLI：请安装 Azure CLI 并执行 az login，或在配置中设置 todo_devops_pat。", ex);
        }
    }

    private static (string FileName, string Prefix) ResolveAzCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            // az 通常是 az.cmd，需要经过 cmd /c 才能稳定捕获输出
            return ("cmd.exe", "/c ");
        }

        return ("az", "");
    }

    private static string FirstLine(string text)
    {
        var line = text.Replace("\r\n", "\n").Split('\n').FirstOrDefault(part => part.Trim().Length > 0) ?? "";
        line = line.Trim();
        return line.Length <= 160 ? line : line[..160] + "…";
    }

    /// <summary>解析 az cli JSON 输出的小工具（保留给未来扩展）。</summary>
    internal static string? TryReadJsonString(string json, string property)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty(property, out var value) ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
