using System.Text.Json;

namespace AiQuotaPlugin.Ai;

/// <summary>
/// 把 <see cref="AiProviderDefinition"/> 解析成运行时参数：凭据、地址、模型、命令。
/// 旧配置键（deepseek_* / opencode_go_* / ai_agent_command 等）仍按定义里的 ConfigKey 生效，零迁移。
/// </summary>
internal static class AiProviderResolver
{
    /// <summary>解析 API Key：配置键 → Key 简写 → auth 文件，先命中先用。</summary>
    public static string? ResolveKey(AiProviderDefinition definition, Func<string, string?> getConfig)
    {
        if (!string.IsNullOrWhiteSpace(definition.KeyConfigKey))
        {
            var configured = TrimOrNull(getConfig(definition.KeyConfigKey!));
            if (configured != null) return configured;
        }

        if (!string.IsNullOrWhiteSpace(definition.Key))
        {
            var resolved = ResolveKeySpec(definition.Key!.Trim(), getConfig);
            if (!string.IsNullOrWhiteSpace(resolved)) return resolved;
        }

        return ReadAuthKey(definition, getConfig);
    }

    /// <summary>解析接口地址：配置键覆盖 → BaseUrl。</summary>
    public static string ResolveEndpoint(AiProviderDefinition definition, Func<string, string?> getConfig)
    {
        var configured = !string.IsNullOrWhiteSpace(definition.BaseUrlConfigKey)
            ? TrimOrNull(getConfig(definition.BaseUrlConfigKey!))
            : null;
        return configured ?? (definition.BaseUrl ?? "").Trim();
    }

    /// <summary>解析模型列表：配置键覆盖 → Models → ["default"]。</summary>
    public static IReadOnlyList<string> ResolveModels(AiProviderDefinition definition, Func<string, string?> getConfig)
    {
        var raw = !string.IsNullOrWhiteSpace(definition.ModelsConfigKey)
            ? TrimOrNull(getConfig(definition.ModelsConfigKey!))
            : null;
        raw ??= TrimOrNull(definition.Models);
        return AiCredentials.ParseModels(raw, "default");
    }

    public static string ResolveDefaultModel(AiProviderDefinition definition, IReadOnlyList<string> models)
    {
        var configured = TrimOrNull(definition.DefaultModel);
        if (configured != null) return configured;
        return models.Count > 0 ? models[0] : "default";
    }

    /// <summary>解析命令行：配置键覆盖 → Command。</summary>
    public static string ResolveCommand(AiProviderDefinition definition, Func<string, string?> getConfig)
    {
        if (!string.IsNullOrWhiteSpace(definition.CommandConfigKey))
        {
            var configured = TrimOrNull(getConfig(definition.CommandConfigKey!));
            if (configured != null) return configured;
        }
        return (definition.Command ?? "").Trim();
    }

    public static string ExpandHome(string path)
    {
        var trimmed = path.Trim();
        if (trimmed == "~") return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (trimmed.StartsWith("~/", StringComparison.Ordinal) || trimmed.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, trimmed[2..]);
        }
        return trimmed;
    }

    private static string? ResolveKeySpec(string spec, Func<string, string?> getConfig)
    {
        if (spec.StartsWith("config:", StringComparison.OrdinalIgnoreCase))
            return TrimOrNull(getConfig(spec["config:".Length..]));

        if (spec.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
            return TrimOrNull(Environment.GetEnvironmentVariable(spec["env:".Length..]));

        if (spec.StartsWith("auth:", StringComparison.OrdinalIgnoreCase))
        {
            var rest = spec["auth:".Length..];
            var hash = rest.LastIndexOf('#');
            var file = hash >= 0 ? rest[..hash] : rest;
            var jsonPath = hash >= 0 ? rest[(hash + 1)..] : "opencode-go.key";
            return ReadAuthFileKey(ExpandHome(file), jsonPath);
        }

        // 没有前缀：按字面量 Key 处理（方便直接把 Key 写进 ai-providers.json）
        return TrimOrNull(spec);
    }

    private static string? ReadAuthKey(AiProviderDefinition definition, Func<string, string?> getConfig)
    {
        if (string.IsNullOrWhiteSpace(definition.KeyAuthFile) && string.IsNullOrWhiteSpace(definition.KeyAuthJsonPath))
            return null;

        if (!string.IsNullOrWhiteSpace(definition.AutoReadConfigKey) &&
            string.Equals(getConfig(definition.AutoReadConfigKey), "false", StringComparison.OrdinalIgnoreCase))
            return null;

        var configuredPath = !string.IsNullOrWhiteSpace(definition.AuthFileConfigKey)
            ? TrimOrNull(getConfig(definition.AuthFileConfigKey!))
            : null;

        var path = configuredPath != null
            ? ExpandHome(configuredPath)
            : !string.IsNullOrWhiteSpace(definition.KeyAuthFile)
                ? ExpandHome(definition.KeyAuthFile!)
                : AiCredentials.GetDefaultOpenCodeAuthFile();

        var jsonPath = string.IsNullOrWhiteSpace(definition.KeyAuthJsonPath)
            ? "opencode-go.key"
            : definition.KeyAuthJsonPath!;

        return ReadAuthFileKey(path, jsonPath);
    }

    /// <summary>读取 auth.json 里某个点分路径的字符串值；任何异常都按未配置处理，不写日志也不上抛。</summary>
    private static string? ReadAuthFileKey(string path, string jsonPath)
    {
        try
        {
            if (!File.Exists(path)) return null;

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var node = document.RootElement;
            foreach (var segment in jsonPath.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(segment, out node))
                    return null;
            }

            return node.ValueKind == JsonValueKind.String ? TrimOrNull(node.GetString()) : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
