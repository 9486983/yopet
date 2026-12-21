using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using yopet.Sdk.Ai;

namespace AiQuotaPlugin.Ai;

/// <summary>
/// 本机 CLI 子进程的通用执行器 —— 所有 agent 类来源（opencode / claude / 用户自定义命令）共用。
/// 命令、超时、提示词拼装全部参数化，不再按来源写执行代码。
/// </summary>
internal static class CliCommand
{
    private static readonly Regex AnsiEscape = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);

    /// <summary>把对话消息拼成单段纯文本提示词。</summary>
    public static string BuildPrompt(IReadOnlyList<AiChatMessage> messages)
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

    /// <summary>运行一条命令模板（{prompt} 占位；没有占位则把 prompt 追加到末尾），返回去除 ANSI 的 stdout。</summary>
    public static async Task<string> RunAsync(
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

        // 解析成完整路径再启动：GUI 应用拿到的 PATH 可能比终端窄（尤其 macOS），
        // 探测阶段用 CliLocator 找到的可执行文件这里必须用同一个结果，否则会出现「检测到却启动不了」。
        var executable = AgentHubPlugin.Modules.CliLocator.Resolve(parts[0]) ?? parts[0];

        var startInfo = new ProcessStartInfo(executable)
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

    /// <summary>命令的第一个可执行文件是否存在（绝对路径看文件，否则在 PATH 里按平台扩展名找）。</summary>
    public static bool CanRun(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;

        var tokens = Tokenize(command);
        return tokens.Count > 0 && !string.IsNullOrWhiteSpace(tokens[0])
               && AgentHubPlugin.Modules.CliLocator.CommandExists(tokens[0]);
    }

    /// <summary>命令里第一个可执行文件的名字（小写，用于去重/展示）。</summary>
    public static string ExecutableName(string command)
    {
        var tokens = Tokenize(command);
        if (tokens.Count == 0) return "";

        var name = Path.GetFileName(tokens[0]);
        if (OperatingSystem.IsWindows())
        {
            foreach (var extension in new[] { ".exe", ".cmd", ".bat", ".com" })
            {
                if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    name = name[..^extension.Length];
                    break;
                }
            }
        }

        return name.ToLowerInvariant();
    }

    public static string Shorten(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var value = text.Trim();
        return value.Length <= max ? value : value[..max] + "…";
    }
}
