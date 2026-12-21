using System.Text.Json;

namespace AiQuotaPlugin.Ai;

/// <summary>
/// AI 凭据解析的唯一入口 —— 额度查询与聊天能力共用，避免两边各读一份 Key。
/// 所有方法只返回内存中的字符串，不写日志、不落盘、不放进可序列化的 DTO。
/// </summary>
internal static class AiCredentials
{
    public const string OpenCodeGoKey = "opencode_go_key";
    public const string OpenCodeGoAutoRead = "opencode_go_auto_read";
    public const string OpenCodeGoAuthFile = "opencode_go_auth_file";
    public const string OpenCodeGoChatUrl = "opencode_go_chat_url";
    public const string OpenCodeGoModels = "opencode_go_models";

    public const string DeepSeekKey = "deepseek_api_key";
    public const string DeepSeekChatUrl = "deepseek_chat_url";
    public const string DeepSeekModels = "deepseek_models";

    public const string ShareEnabled = "ai_share_enabled";
    public const string AgentCommand = "ai_agent_command";

    public const string DefaultOpenCodeGoChatUrl = "https://opencode.ai/inference/go/v1/chat/completions";
    public const string DefaultDeepSeekChatUrl = "https://api.deepseek.com/chat/completions";

    public const string DefaultOpenCodeGoModels =
        "deepseek-v4.1-flash,deepseek-v4-pro,glm-5.4,kimi-k3.1-pro,qwen3.8-max,minimax-m3";

    public const string DefaultDeepSeekModels = "deepseek-chat,deepseek-reasoner";

    public const string DefaultAgentCommand =
        "opencode run --model opencode-go/deepseek-v4.1-flash {prompt}";

    public static string? ResolveOpenCodeGoKey(Func<string, string?> getConfig)
    {
        var manual = (getConfig(OpenCodeGoKey) ?? "").Trim();
        if (manual.Length > 0) return manual;

        if (string.Equals(getConfig(OpenCodeGoAutoRead), "false", StringComparison.OrdinalIgnoreCase))
            return null;

        return TryReadAuthKey(getConfig(OpenCodeGoAuthFile));
    }

    public static string? ResolveDeepSeekKey(Func<string, string?> getConfig) =>
        NullIfWhiteSpace(getConfig(DeepSeekKey));

    public static string GetChatUrl(Func<string, string?> getConfig, string key, string fallback) =>
        NullIfWhiteSpace(getConfig(key)) ?? fallback;

    public static IReadOnlyList<string> ParseModels(string? raw, string fallback)
    {
        var value = NullIfWhiteSpace(raw) ?? fallback;
        var models = value
            .Split(new[] { ',', '，', ';', '；', '、', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(model => model.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return models.Count > 0 ? models : fallback.Split(',').Select(item => item.Trim()).ToList();
    }

    /// <summary>opencode 默认登录信息位置（遵循 XDG_DATA_HOME）。</summary>
    public static string GetDefaultOpenCodeAuthFile()
    {
        var dataRoot = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            dataRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local", "share");
        }

        return Path.Combine(dataRoot, "opencode", "auth.json");
    }

    /// <summary>从 opencode auth.json 读取 Go 订阅 Key（只读，不修改原文件）。</summary>
    public static string? TryReadAuthKey(string? configuredPath)
    {
        var path = NullIfWhiteSpace(configuredPath) ?? GetDefaultOpenCodeAuthFile();

        try
        {
            if (!File.Exists(path)) return null;

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.TryGetProperty("opencode-go", out var go)
                && go.TryGetProperty("key", out var key))
                return NullIfWhiteSpace(key.GetString());
        }
        catch (Exception)
        {
            // 登录信息读不到按未配置处理，绝不把异常内容写进 UI
        }

        return null;
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
