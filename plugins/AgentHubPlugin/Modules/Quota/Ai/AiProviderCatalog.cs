using System.Text.Json;
using System.Text.Json.Nodes;

namespace AiQuotaPlugin.Ai;

/// <summary>
/// AI 来源目录 —— 把「有哪些 AI 来源、怎么调」从代码搬到数据里：
/// <list type="number">
/// <item>内置默认（<see cref="BuiltInJson"/>，只留出厂条目：opencode-go / deepseek / agent + 常见 CLI 的自动探测规则）；</item>
/// <item>用户文件 <c>ai-providers.json</c>（与 config.json 同目录）：同 id 字段级覆盖内置，新 id 直接追加，<c>disabled: true</c> 停用；</item>
/// <item>启用条件 <c>detect</c>：command:xxx / path:~/xxx，不满足的条目自动忽略。</item>
/// </list>
/// 新增来源只需要改 JSON，不再改代码；只有当需要某种全新的调用方式（比如非 OpenAI 协议）才需要新增实现类。
/// </summary>
internal static class AiProviderCatalog
{
    private static readonly JsonSerializerOptions DefinitionOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>用户来源配置文件：与 config.json 同目录（%APPDATA%\yopet\ai-providers.json）。</summary>
    public static string UserFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "yopet", "ai-providers.json");

    /// <summary>出厂默认来源（数据，不是类）。用户文件可逐字段覆盖/停用。</summary>
    internal const string BuiltInJson = """
    [
      {
        "id": "opencode-go",
        "nameKey": "OpenCodeGo_Short",
        "emoji": "🟢",
        "kind": "http",
        "order": 10,
        "baseUrl": "https://opencode.ai/inference/go/v1/chat/completions",
        "baseUrlConfigKey": "opencode_go_chat_url",
        "models": "deepseek-v4.1-flash,deepseek-v4-pro,glm-5.4,kimi-k3.1-pro,qwen3.8-max,minimax-m3",
        "modelsConfigKey": "opencode_go_models",
        "keyConfigKey": "opencode_go_key",
        "keyAuthJsonPath": "opencode-go.key",
        "authFileConfigKey": "opencode_go_auth_file",
        "autoReadConfigKey": "opencode_go_auto_read",
        "userAgent": "opencode/1.19.5",
        "sessionHeader": "x-opencode-session"
      },
      {
        "id": "deepseek",
        "nameKey": "DeepSeek_Short",
        "emoji": "🐳",
        "kind": "http",
        "order": 20,
        "baseUrl": "https://api.deepseek.com/chat/completions",
        "baseUrlConfigKey": "deepseek_chat_url",
        "models": "deepseek-chat,deepseek-reasoner",
        "modelsConfigKey": "deepseek_models",
        "keyConfigKey": "deepseek_api_key",
        "userAgent": "yopet-ai/1.0"
      },
      {
        "id": "agent",
        "nameKey": "Agent_Short",
        "emoji": "🤖",
        "kind": "agent",
        "order": 30,
        "command": "opencode run --model opencode-go/deepseek-v4.1-flash {prompt}",
        "commandConfigKey": "ai_agent_command"
      },
      {
        "id": "cli-claude",
        "name": "Claude Code",
        "emoji": "🧝",
        "kind": "agent",
        "order": 40,
        "command": "claude -p {prompt}",
        "detect": "command:claude"
      },
      {
        "id": "cli-codex",
        "name": "Codex CLI",
        "emoji": "🌀",
        "kind": "agent",
        "order": 41,
        "command": "codex exec {prompt}",
        "detect": "command:codex"
      },
      {
        "id": "cli-gemini",
        "name": "Gemini CLI",
        "emoji": "💎",
        "kind": "agent",
        "order": 42,
        "command": "gemini -p {prompt}",
        "detect": "command:gemini"
      },
      {
        "id": "cli-opencode",
        "name": "opencode",
        "emoji": "🐚",
        "kind": "agent",
        "order": 43,
        "command": "opencode run {prompt}",
        "detect": "command:opencode"
      }
    ]
    """;

    /// <summary>首次运行生成的用户文件模板（全部示例都默认停用，改写后把 disabled 改成 false 即生效）。</summary>
    internal const string UserFileTemplate = """
    {
      // yopet AI 来源配置（与 config.json 同目录）。改完保存，重启 yopet 后生效。
      // kind=http：任意 OpenAI 兼容的 chat/completions 接口；
      //   key 支持：config:配置键名 | env:环境变量名 | auth:文件#a.b（文件支持 ~）| 直接写 Key 字面量。
      // kind=agent：本机 CLI 子进程，command 里用 {prompt} 占位（没有占位则把提示词追加到末尾）。
      // id 与内置来源（opencode-go / deepseek / agent / cli-claude / cli-codex / cli-gemini / cli-opencode）相同时
      // 覆盖对应内置条目；"disabled": true 可停用任意条目。下面两个是示例，默认停用。
      "providers": [
        {
          "id": "openai-compatible-example",
          "name": "OpenAI 兼容示例",
          "emoji": "🌐",
          "kind": "http",
          "order": 50,
          "baseUrl": "https://api.example.com/v1/chat/completions",
          "key": "env:EXAMPLE_API_KEY",
          "models": "model-a, model-b",
          "defaultModel": "model-a",
          "disabled": true
        },
        {
          "id": "local-cli-example",
          "name": "本地 CLI 示例",
          "emoji": "🖥️",
          "kind": "agent",
          "order": 60,
          "command": "my-agent --prompt {prompt}",
          "detect": "command:my-agent",
          "disabled": true
        }
      ]
    }
    """;

    /// <summary>用户文件不存在时写一份带注释的模板，让「可以自己加来源」这件事看得见。</summary>
    public static void EnsureUserFile(Action<string>? log = null, string? userFile = null)
    {
        try
        {
            var path = userFile ?? UserFile;
            if (File.Exists(path)) return;

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

            File.WriteAllText(path, UserFileTemplate);
            log?.Invoke($"已生成 AI 来源配置模板: {path}");
        }
        catch (Exception ex)
        {
            log?.Invoke($"写入 AI 来源配置模板失败（不影响内置来源）: {ex.Message}");
        }
    }

    /// <summary>
    /// 合并并解析全部来源：内置 → 用户文件覆盖/追加 → 过滤 disabled / 未通过 detect → 去掉与显式 agent 命令重复的探测条目。
    /// </summary>
    public static IReadOnlyList<AiProviderDefinition> LoadDefinitions(
        Func<string, string?> getConfig,
        string? userFile = null,
        Action<string>? log = null)
    {
        var ordered = new List<JsonObject>();
        var byId = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in ParseArray(BuiltInJson, log, "内置来源"))
        {
            var id = ReadId(node);
            if (id == null) continue;
            node["id"] = id;
            ordered.Add(node);
            byId[id] = node;
        }

        var path = userFile ?? UserFile;
        if (File.Exists(path))
        {
            try
            {
                var text = File.ReadAllText(path);
                foreach (var userNode in ParseUserFile(text, log))
                {
                    var id = ReadId(userNode);
                    if (id == null)
                    {
                        log?.Invoke("ai-providers.json 里有缺少 id 的条目，已跳过");
                        continue;
                    }

                    if (byId.TryGetValue(id, out var existing))
                    {
                        // 字段级覆盖：用户写了的字段覆盖内置，没写的保留内置值
                        foreach (var (key, value) in userNode.ToList())
                        {
                            if (key.Equals("id", StringComparison.OrdinalIgnoreCase)) continue;
                            existing[key] = value?.DeepClone();
                        }
                    }
                    else
                    {
                        var clone = (JsonObject)userNode.DeepClone();
                        clone["id"] = id;
                        ordered.Add(clone);
                        byId[id] = clone;
                    }
                }
            }
            catch (Exception ex)
            {
                log?.Invoke($"读取 {path} 失败，仅使用内置来源: {ex.Message}");
            }
        }

        var definitions = new List<AiProviderDefinition>();
        foreach (var node in ordered)
        {
            AiProviderDefinition? definition;
            try
            {
                definition = node.Deserialize<AiProviderDefinition>(DefinitionOptions);
            }
            catch (Exception ex)
            {
                log?.Invoke($"AI 来源定义无法解析，已跳过: {ex.Message}");
                continue;
            }

            if (definition == null || string.IsNullOrWhiteSpace(definition.Id)) continue;
            if (definition.Disabled) continue;
            if (!PassesDetect(definition.Detect)) continue;
            definitions.Add(definition);
        }

        // 显式 agent 命令（如默认的 opencode run …）用到的可执行文件，不再重复生成自动探测条目
        var explicitExecutables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var explicitDefinition in definitions.Where(item => IsKind(item, AiProviderDefinition.KindAgent) && string.IsNullOrWhiteSpace(item.Detect)))
        {
            var executable = CliCommand.ExecutableName(AiProviderResolver.ResolveCommand(explicitDefinition, getConfig));
            if (executable.Length > 0) explicitExecutables.Add(executable);
        }

        definitions.RemoveAll(item =>
            !string.IsNullOrWhiteSpace(item.Detect)
            && IsKind(item, AiProviderDefinition.KindAgent)
            && explicitExecutables.Contains(CliCommand.ExecutableName(AiProviderResolver.ResolveCommand(item, getConfig))));

        return definitions
            .OrderBy(item => item.Order)
            .ThenBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>把定义实例化成可用的聊天来源（http → HttpChatProvider，agent → CliChatProvider）。</summary>
    public static IReadOnlyList<IAiChatProvider> BuildChatProviders(
        Func<string, string?> getConfig,
        Func<string, string> localize,
        HttpClient http,
        string? userFile = null,
        Action<string>? log = null)
    {
        var providers = new List<IAiChatProvider>();

        foreach (var definition in LoadDefinitions(getConfig, userFile, log))
        {
            if (IsKind(definition, AiProviderDefinition.KindAgent))
            {
                providers.Add(new CliChatProvider(definition, getConfig, localize));
            }
            else if (IsKind(definition, AiProviderDefinition.KindHttp))
            {
                providers.Add(new HttpChatProvider(definition, getConfig, localize, http));
            }
            else
            {
                log?.Invoke($"AI 来源 {definition.Id} 的 kind「{definition.Kind}」不受支持，已跳过");
            }
        }

        return providers;
    }

    private static bool IsKind(AiProviderDefinition definition, string kind) =>
        string.Equals(definition.Kind, kind, StringComparison.OrdinalIgnoreCase);

    private static bool PassesDetect(string? detect)
    {
        if (string.IsNullOrWhiteSpace(detect)) return true;

        var spec = detect.Trim();
        if (spec.StartsWith("command:", StringComparison.OrdinalIgnoreCase))
            return CliCommand.CanRun(spec["command:".Length..]);

        if (spec.StartsWith("path:", StringComparison.OrdinalIgnoreCase))
        {
            var path = AiProviderResolver.ExpandHome(spec["path:".Length..]);
            return File.Exists(path) || Directory.Exists(path);
        }

        return true;
    }

    private static string? ReadId(JsonObject node)
    {
        if (node["id"] is JsonValue value && value.TryGetValue<string>(out var id))
        {
            id = id.Trim();
            return id.Length > 0 ? id : null;
        }

        return null;
    }

    private static IEnumerable<JsonObject> ParseArray(string json, Action<string>? log, string label)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: DocumentOptions);
        }
        catch (Exception ex)
        {
            log?.Invoke($"{label}定义解析失败: {ex.Message}");
            yield break;
        }

        if (root is not JsonArray array)
        {
            log?.Invoke($"{label}定义不是一个数组，已忽略");
            yield break;
        }

        foreach (var node in array)
        {
            if (node is JsonObject item) yield return item;
        }
    }

    private static IEnumerable<JsonObject> ParseUserFile(string text, Action<string>? log)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text, documentOptions: DocumentOptions);
        }
        catch (Exception ex)
        {
            log?.Invoke($"ai-providers.json 解析失败，已忽略用户配置: {ex.Message}");
            yield break;
        }

        JsonArray? array = root switch
        {
            JsonArray direct => direct,
            JsonObject obj when obj["providers"] is JsonArray nested => nested,
            _ => null,
        };

        if (array == null)
        {
            log?.Invoke("ai-providers.json 需要是 {\"providers\": [...]} 或直接是数组，已忽略用户配置");
            yield break;
        }

        foreach (var node in array)
        {
            if (node is JsonObject item) yield return item;
        }
    }
}
