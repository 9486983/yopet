using TodoPlugin.Core;

namespace TodoPlugin.Summarization;

public sealed record SummarizerSelection(IMailSummarizer Summarizer, string Note);

/// <summary>
/// 汇总引擎选择：优先 OpenCode Go 订阅，其次 DeepSeek Key，再次本地 Agent CLI，最后离线模板。
/// 显式选择的引擎不可用时也会按这条链路优雅降级，并给出一条提示。
/// </summary>
public static class SummarizerFactory
{
    public const string OpenCodeGoEndpoint = "https://opencode.ai/inference/go/v1/chat/completions";
    public const string DeepSeekEndpoint = "https://api.deepseek.com/chat/completions";
    public const string DefaultUserAgent = "opencode/1.19.5";

    public static SummarizerSelection Create(TodoOptions options, HttpClient http, Action<string>? warn = null)
    {
        var engine = (options.Engine ?? "auto").Trim().ToLowerInvariant();
        var canOpenCode = !string.IsNullOrWhiteSpace(options.OpenCodeGoKey);
        var canDeepSeek = !string.IsNullOrWhiteSpace(options.DeepSeekKey);
        var canAgent = CanRunAgent(options.AgentCommand);

        switch (engine)
        {
            case "opencode-go" or "opencode" or "go":
                if (canOpenCode) return OpenCodeGo(options, http);
                warn?.Invoke("未找到 OpenCode Go 凭据（Key 或本机 opencode 登录信息），改用其它引擎");
                break;

            case "deepseek":
                if (canDeepSeek) return DeepSeek(options, http);
                warn?.Invoke("未配置 DeepSeek API Key，改用其它引擎");
                break;

            case "agent-cli" or "agent":
                if (canAgent) return Agent(options);
                warn?.Invoke("本地 Agent 命令为空，改用其它引擎");
                break;

            case "offline":
                return Offline();
        }

        if (canOpenCode) return OpenCodeGo(options, http);
        if (canDeepSeek) return DeepSeek(options, http);
        if (canAgent) return Agent(options);

        warn?.Invoke("没有可用的模型凭据，本次将使用离线关键词模板");
        return Offline();
    }

    private static SummarizerSelection OpenCodeGo(TodoOptions options, HttpClient http) =>
        new(
            new OpenAiChatSummarizer(
                http,
                "OpenCode Go",
                OpenCodeGoEndpoint,
                options.OpenCodeGoKey,
                options.Model,
                DefaultUserAgent,
                Guid.NewGuid().ToString()),
            "OpenCode Go · " + options.Model);

    private static SummarizerSelection DeepSeek(TodoOptions options, HttpClient http) =>
        new(
            new OpenAiChatSummarizer(
                http,
                "DeepSeek",
                DeepSeekEndpoint,
                options.DeepSeekKey,
                "deepseek-chat",
                "yopet-todo/1.0"),
            "DeepSeek · deepseek-chat");

    private static SummarizerSelection Agent(TodoOptions options) =>
        new(new AgentCliSummarizer(options.AgentCommand), "本地 Agent");

    private static SummarizerSelection Offline() =>
        new(new OfflineSummarizer(), "离线模板");

    /// <summary>命令的第一个 token 能在 PATH 里找到时才认为本机 Agent 可用。</summary>
    private static bool CanRunAgent(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;

        var tokens = AgentCliSummarizer.Tokenize(command);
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
}
