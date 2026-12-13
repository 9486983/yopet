using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using yopet.Sdk.Ai;

namespace AiQuotaPlugin.Ai;

/// <summary>
/// 本机 Agent CLI 能力（默认 opencode run）。
/// 走用户本机已登录的 Agent，不需要把 Key 交给调用方。
/// </summary>
internal sealed class AgentChatProvider : IAiChatProvider
{
    private static readonly Regex AnsiEscape = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);

    private readonly Func<string, string?> _getConfig;
    private readonly Func<string, string> _localize;

    public AgentChatProvider(Func<string, string?> getConfig, Func<string, string> localize)
    {
        _getConfig = getConfig;
        _localize = localize;
    }

    public string Id => "agent";

    public int Order => 30;

    public AiProviderInfo Info
    {
        get
        {
            var command = GetCommand();
            return new AiProviderInfo(
                Id,
                _localize("Agent_Short"),
                "🖥️",
                AiProviderKind.Agent,
                CanRun(command),
                new[] { "default" },
                "default");
        }
    }

    public async Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken)
    {
        var command = GetCommand();
        if (!CanRun(command))
            return new AiChatResult(false, "", Id, "default", "本机 Agent 命令不可用");

        var prompt = BuildPrompt(request.Messages);
        var timeout = Math.Clamp(request.TimeoutSeconds + 60, 60, 600);

        try
        {
            var output = await RunAsync(command, prompt, timeout, cancellationToken);
            return new AiChatResult(true, output, Id, "default");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AiChatResult(false, "", Id, "default", Shorten(ex.Message, 240));
        }
    }

    private string GetCommand()
    {
        var configured = (_getConfig(AiCredentials.AgentCommand) ?? "").Trim();
        return configured.Length > 0 ? configured : AiCredentials.DefaultAgentCommand;
    }

    private static string BuildPrompt(IReadOnlyList<AiChatMessage> messages)
    {
        var builder = new StringBuilder();
        foreach (var message in messages)
        {
            if (builder.Length > 0) builder.AppendLine();
            builder.Append('[').Append(message.Role).AppendLine("]");
            builder.AppendLine(message.Content);
        }

        return builder.ToString();
    }

    private static async Task<string> RunAsync(
        string command,
        string prompt,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var parts = Tokenize(command);
        if (parts.Count == 0) throw new InvalidOperationException("Agent 命令为空");

        var arguments = new List<string>();
        var hasPlaceholder = false;

        foreach (var part in parts.Skip(1))
        {
            if (part.Contains("{prompt}", StringComparison.Ordinal))
            {
                hasPlaceholder = true;
                arguments.Add(part.Replace("{prompt}", prompt, StringComparison.Ordinal));
            }
            else
            {
                arguments.Add(part);
            }
        }

        if (!hasPlaceholder) arguments.Add(prompt);

        var startInfo = new ProcessStartInfo(parts[0])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start()) throw new InvalidOperationException($"无法启动 {parts[0]}");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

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

            throw new TimeoutException($"本机 Agent 超时（{timeoutSeconds}s）");
        }

        var stdout = AnsiEscape.Replace(await stdoutTask, "");
        var stderr = AnsiEscape.Replace(await stderrTask, "");

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"本机 Agent 退出码 {process.ExitCode}: {Shorten(stderr, 240)}");

        if (string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException("本机 Agent 没有返回内容");

        return stdout;
    }

    /// <summary>拆分命令行（支持引号，不做变量展开）。</summary>
    public static List<string> Tokenize(string command)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var quote = '\0';
        var hasToken = false;

        foreach (var character in command)
        {
            if (quote != '\0')
            {
                if (character == quote) quote = '\0';
                else current.Append(character);
                continue;
            }

            if (character is '"' or '\'')
            {
                quote = character;
                hasToken = true;
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                if (hasToken || current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                continue;
            }

            current.Append(character);
        }

        if (current.Length > 0 || hasToken) tokens.Add(current.ToString());
        return tokens;
    }

    public static bool CanRun(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;

        var tokens = Tokenize(command);
        if (tokens.Count == 0 || string.IsNullOrWhiteSpace(tokens[0])) return false;

        var executable = tokens[0];
        if (Path.IsPathRooted(executable)) return File.Exists(executable);

        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) return false;

        var extensions = OperatingSystem.IsWindows()
            ? new[] { ".exe", ".cmd", ".bat", ".com", "" }
            : new[] { "" };

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                try
                {
                    if (File.Exists(Path.Combine(directory.Trim(), executable + extension))) return true;
                }
                catch (ArgumentException)
                {
                    // PATH 里有非法字符，跳过
                }
            }
        }

        return false;
    }

    private static string Shorten(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var value = text.Trim();
        return value.Length <= max ? value : value[..max] + "…";
    }
}
