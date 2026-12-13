using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using TodoPlugin.Mail;

namespace TodoPlugin.Summarization;

/// <summary>
/// 走本机 Agent CLI（默认 opencode run）的汇总引擎。
/// 命令里可以用 <c>{prompt}</c> 占位；没有占位时 prompt 会作为最后一个参数追加。
/// </summary>
public sealed class AgentCliSummarizer : IMailSummarizer
{
    private static readonly Regex AnsiEscape = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);

    private readonly string _command;

    public AgentCliSummarizer(string command)
    {
        _command = command ?? throw new ArgumentNullException(nameof(command));
    }

    public string Name => "本地 Agent";

    public async Task<MailSummary> SummarizeAsync(MailItem mail, SummarizeContext context, CancellationToken cancellationToken)
    {
        var (system, user) = PromptBuilder.Build(mail, context);
        var content = await RunAsync(system + "\n\n" + user, context.Options.TimeoutSeconds + 60, cancellationToken);
        return JsonSummaryParser.Parse(content, mail, context, Name);
    }

    private async Task<string> RunAsync(string prompt, int timeoutSeconds, CancellationToken cancellationToken)
    {
        var parts = Tokenize(_command);
        if (parts.Count == 0) throw new SummarizerException("本地 Agent 命令为空");

        var executable = parts[0];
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

        if (!process.Start())
            throw new SummarizerException($"无法启动本地 Agent：{executable}");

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

            throw new SummarizerException($"本地 Agent 超时（{timeoutSeconds}s）");
        }

        var stdout = AnsiEscape.Replace(await stdoutTask, "");
        var stderr = AnsiEscape.Replace(await stderrTask, "");

        if (process.ExitCode != 0)
            throw new SummarizerException($"本地 Agent 退出码 {process.ExitCode}：{Shorten(stderr, 300)}");

        if (string.IsNullOrWhiteSpace(stdout))
            throw new SummarizerException("本地 Agent 没有返回内容");

        return stdout;
    }

    /// <summary>拆分命令行（支持双引号和单引号，不做变量展开）。</summary>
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

    private static string Shorten(string text, int max) =>
        string.IsNullOrWhiteSpace(text) ? "" : (text.Length <= max ? text : text[..max] + "…");
}
