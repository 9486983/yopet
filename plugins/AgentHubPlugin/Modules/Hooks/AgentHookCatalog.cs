using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentHooksPlugin;

/// <summary>
/// Agent 活动监测的「数据驱动目录」—— 和 AiProviderCatalog（ai-providers.json）同一思路：
/// Agent 的识别方式、事件来源、钩子接入事件/路径都写在配置里，而不是散落在各个 C# Provider 中写死。
///
/// 生效顺序：内置默认（embedded JSON）→ 用户文件 <c>%APPDATA%\yopet\agent-hooks.json</c> 按 id 覆盖/追加/禁用。
/// 首次启动会把内置默认整份写到用户文件，方便直接改；新增 Agent 只要复用已有的
/// <c>hooks.kind</c>（claude-settings / alma-hooks / dsh-cordis / opencode-plugin / reasonix-windows / none）
/// 和 <c>source.kind</c>（jsonl / events-dir / alma-ws），不用改代码。改完重启 yopet 生效。
/// </summary>
public sealed class AgentHookCatalog
{
    public string FilePath { get; }
    public IReadOnlyList<AgentHookDefinition> Agents => _agents;

    private readonly List<AgentHookDefinition> _agents;

    private AgentHookCatalog(string filePath, List<AgentHookDefinition> agents)
    {
        FilePath = filePath;
        _agents = agents;
    }

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "yopet", "agent-hooks.json");

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>内置默认目录（首次启动会写到用户文件当模板）。</summary>
    public const string BuiltinJson = """
{
  "agents": [
    {
      "id": "reasonix",
      "name": "Reasonix Code",
      "emoji": "🧠",
      "descriptionKey": "ReasonixDesc",
      "order": 10,
      "configPrefix": "reasonix_",
      "detect": {
        "platforms": ["windows"],
        "commands": ["reasonix"],
        "processes": ["reasonix-desktop"],
        "configKey": "reasonix_launch_path"
      },
      "source": { "kind": "events-dir", "path": "~/.petdex/events" },
      "hooks": {
        "kind": "reasonix-windows",
        "root": "~/.reasonix"
      }
    },
    {
      "id": "claude",
      "name": "Claude Code",
      "emoji": "🦾",
      "descriptionKey": "ClaudeDesc",
      "order": 20,
      "configPrefix": "claude_",
      "detect": { "commands": ["claude"] },
      "source": { "kind": "jsonl", "path": "~/.claude/pet-hooks.jsonl" },
      "hooks": {
        "kind": "claude-settings",
        "configPath": "~/.claude/settings.json",
        "scriptDir": "~/.claude/yopet-hooks",
        "events": {
          "UserPromptSubmit": "session_start",
          "PostToolUse": "tool",
          "Stop": "stop",
          "Notification": "notification",
          "SessionEnd": "session_end"
        }
      }
    },
    {
      "id": "opencode",
      "name": "Opencode",
      "emoji": "🌀",
      "descriptionKey": "OpencodeDesc",
      "order": 30,
      "configPrefix": "opencode_",
      "detect": { "commands": ["opencode"] },
      "source": { "kind": "jsonl", "path": "${XDG_CONFIG_HOME:-~/.config}/opencode/yopet-hooks.jsonl" },
      "hooks": {
        "kind": "opencode-plugin",
        "root": "${XDG_CONFIG_HOME:-~/.config}/opencode"
      }
    },
    {
      "id": "alma",
      "name": "Alma",
      "emoji": "✨",
      "descriptionKey": "AlmaDesc",
      "order": 40,
      "configPrefix": "alma_",
      "detect": {
        "commands": ["alma"],
        "paths": ["~/.config/alma/api-spec.md"]
      },
      "source": {
        "kind": "alma-ws",
        "portFile": "~/.config/alma/api-spec.md",
        "path": "~/.config/alma/yopet-hooks/events"
      },
      "hooks": {
        "kind": "alma-hooks",
        "configPath": "~/.config/alma/hooks.json",
        "events": {
          "start": "chat.message.willSend",
          "tool": "tool.willExecute",
          "end": "chat.message.didReceive"
        }
      }
    },
    {
      "id": "dsh",
      "name": "DeepSeek Harness",
      "emoji": "🐋",
      "descriptionKey": "DshDesc",
      "order": 50,
      "configPrefix": "dsh_",
      "detect": {
        "commands": ["dsh"],
        "processes": ["DeepSeek Harness", "deepseek-harness"],
        "configKey": "dsh_launch_path",
        "configLabelKey": "InstallPathLabel",
        "configDescriptionKey": "DshInstallPathDesc"
      },
      "source": { "kind": "events-dir", "path": "${DSH_HOME:-~/.dsh}/yopet-hooks/events" },
      "hooks": {
        "kind": "dsh-cordis",
        "root": "${DSH_HOME:-~/.dsh}",
        "pluginDir": "yopet-hooks",
        "events": {
          "start": "turn/start",
          "tool": "tool/call",
          "assistant": "assistant/message",
          "end": "turn/end"
        }
      }
    }
  ]
}
""";

    /// <summary>加载目录：确保用户文件存在（缺失时写入内置模板），然后内置 + 用户覆盖合并。</summary>
    public static AgentHookCatalog Load(Action<string>? log = null)
    {
        var path = DefaultFilePath;
        EnsureUserFile(path, log);

        List<AgentHookDefinition> builtin;
        try
        {
            builtin = ParseDefinitions(BuiltinJson);
        }
        catch (Exception ex)
        {
            log?.Invoke($"内置 agent-hooks 目录解析失败: {ex.Message}");
            builtin = new List<AgentHookDefinition>();
        }

        var result = new List<AgentHookDefinition>(builtin);

        try
        {
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                var user = ParseDefinitions(text);
                foreach (var def in user)
                {
                    if (string.IsNullOrWhiteSpace(def.Id)) continue;
                    var index = result.FindIndex(a => string.Equals(a.Id, def.Id, StringComparison.OrdinalIgnoreCase));
                    if (index >= 0) result[index] = def;
                    else result.Add(def);
                }
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"agent-hooks.json 解析失败，已忽略用户覆盖: {ex.Message}");
        }

        return new AgentHookCatalog(
            path,
            result.Where(a => !a.Disabled && !string.IsNullOrWhiteSpace(a.Id)).OrderBy(a => a.Order).ToList());
    }

    private static void EnsureUserFile(string path, Action<string>? log)
    {
        try
        {
            if (File.Exists(path)) return;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, BuiltinJson, new UTF8Encoding(false));
            log?.Invoke($"已生成 Agent 活动目录模板: {path}");
        }
        catch (Exception ex)
        {
            log?.Invoke($"写入 agent-hooks.json 模板失败: {ex.Message}");
        }
    }

    private static List<AgentHookDefinition> ParseDefinitions(string json)
    {
        var list = new List<AgentHookDefinition>();
        using var doc = JsonDocument.Parse(json, JsonOptions);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return list;
        if (!doc.RootElement.TryGetProperty("agents", out var agents) || agents.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in agents.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = GetString(item, "id");
            if (string.IsNullOrWhiteSpace(id)) continue;

            var detectEl = GetObject(item, "detect");
            var sourceEl = GetObject(item, "source");
            var hooksEl = GetObject(item, "hooks");

            list.Add(new AgentHookDefinition
            {
                Id = id!,
                Name = GetString(item, "name") ?? id!,
                Emoji = GetString(item, "emoji") ?? "🤖",
                DescriptionKey = GetString(item, "descriptionKey") ?? "",
                Description = GetString(item, "description") ?? "",
                Order = GetInt(item, "order", 100),
                ConfigPrefix = GetString(item, "configPrefix") ?? (id + "_"),
                Disabled = GetBool(item, "disabled", false),
                Detect = new AgentDetectDefinition
                {
                    Platforms = GetStringList(detectEl, "platforms"),
                    Commands = GetStringList(detectEl, "commands"),
                    Paths = GetStringList(detectEl, "paths").Select(p => ExpandPath(p) ?? p).ToList(),
                    Processes = GetStringList(detectEl, "processes"),
                    ConfigKey = GetString(detectEl, "configKey"),
                    ConfigLabelKey = GetString(detectEl, "configLabelKey") ?? "InstallPathLabel",
                    ConfigDescriptionKey = GetString(detectEl, "configDescriptionKey") ?? "InstallPathDesc",
                },
                Source = new AgentSourceDefinition
                {
                    Kind = (GetString(sourceEl, "kind") ?? "jsonl").ToLowerInvariant(),
                    Path = ExpandPath(GetString(sourceEl, "path")),
                    PortFile = ExpandPath(GetString(sourceEl, "portFile")),
                },
                Hooks = new AgentHooksDefinition
                {
                    Kind = (GetString(hooksEl, "kind") ?? "none").ToLowerInvariant(),
                    Root = ExpandPath(GetString(hooksEl, "root")),
                    ConfigPath = ExpandPath(GetString(hooksEl, "configPath")),
                    ScriptDir = ExpandPath(GetString(hooksEl, "scriptDir")),
                    PluginDir = GetString(hooksEl, "pluginDir") ?? "yopet-hooks",
                    Events = GetStringMap(hooksEl, "events"),
                },
            });
        }

        return list;
    }

    // ── JSON 小工具 ──

    private static JsonElement? GetObject(JsonElement? parent, string name)
    {
        if (parent is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.Object)
            return el;
        return null;
    }

    private static string? GetString(JsonElement? parent, string name)
    {
        if (parent is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.String)
            return el.GetString();
        return null;
    }

    private static int GetInt(JsonElement? parent, string name, int fallback)
    {
        if (parent is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.Number
            && el.TryGetInt32(out var v))
            return v;
        return fallback;
    }

    private static bool GetBool(JsonElement? parent, string name, bool fallback)
    {
        if (parent is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(name, out var el))
        {
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.False) return false;
        }
        return fallback;
    }

    private static List<string> GetStringList(JsonElement? parent, string name)
    {
        var list = new List<string>();
        if (parent is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s)
                    list.Add(s);
            }
        }
        return list;
    }

    private static Dictionary<string, string> GetStringMap(JsonElement? parent, string name)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (parent is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in el.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is { Length: > 0 } v)
                    map[prop.Name] = v;
            }
        }
        return map;
    }

    /// <summary>展开路径里的 <c>~</c>、<c>${VAR}</c>、<c>${VAR:-默认值}</c>。</summary>
    public static string? ExpandPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return raw;

        var expanded = Regex.Replace(raw, @"\$\{(\w+)(?::-([^}]*))?\}", m =>
        {
            var name = m.Groups[1].Value;
            var fallback = m.Groups[2].Success ? m.Groups[2].Value : "";
            var value = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrEmpty(value) ? fallback : value;
        });

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (expanded == "~") return home;
        if (expanded.StartsWith("~/", StringComparison.Ordinal) || expanded.StartsWith("~\\", StringComparison.Ordinal))
            expanded = Path.Combine(home, expanded[2..]);

        return expanded;
    }
}

public sealed class AgentHookDefinition
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Emoji { get; init; } = "";
    public string DescriptionKey { get; init; } = "";
    public string Description { get; init; } = "";
    public int Order { get; init; } = 100;
    public string ConfigPrefix { get; init; } = "";
    public bool Disabled { get; init; }

    public AgentDetectDefinition Detect { get; init; } = new();
    public AgentSourceDefinition Source { get; init; } = new();
    public AgentHooksDefinition Hooks { get; init; } = new();

    /// <summary>按 detect 配置判断是否已安装：平台、命令、路径、进程、用户配置的安装位置。</summary>
    public bool IsDetected(Func<string, string?>? getConfig)
    {
        if (Detect.Platforms.Count > 0 && !Detect.Platforms.Any(MatchesPlatform))
            return false;

        foreach (var command in Detect.Commands)
        {
            if (AgentHubPlugin.Modules.CliLocator.CommandExists(command)) return true;
        }

        foreach (var path in Detect.Paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (File.Exists(path) || Directory.Exists(path)) return true;
        }

        foreach (var process in Detect.Processes)
        {
            if (IsProcessRunning(process)) return true;
        }

        if (!string.IsNullOrEmpty(Detect.ConfigKey) && getConfig != null)
        {
            var configured = (getConfig(Detect.ConfigKey!) ?? "").Trim().Trim('"');
            if (configured.Length > 0
                && (AgentHubPlugin.Modules.CliLocator.CommandExists(configured) || Directory.Exists(configured)))
                return true;
        }

        return false;
    }

    private static bool MatchesPlatform(string platform) => platform.Trim().ToLowerInvariant() switch
    {
        "windows" or "win" => OperatingSystem.IsWindows(),
        "macos" or "mac" or "osx" => OperatingSystem.IsMacOS(),
        "linux" => OperatingSystem.IsLinux(),
        _ => false,
    };

    private static bool IsProcessRunning(string name)
    {
        try
        {
            return System.Diagnostics.Process.GetProcessesByName(name).Length > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

public sealed class AgentDetectDefinition
{
    public List<string> Platforms { get; init; } = new();
    public List<string> Commands { get; init; } = new();
    public List<string> Paths { get; init; } = new();
    public List<string> Processes { get; init; } = new();
    public string? ConfigKey { get; init; }
    public string ConfigLabelKey { get; init; } = "InstallPathLabel";
    public string ConfigDescriptionKey { get; init; } = "InstallPathDesc";
}

public sealed class AgentSourceDefinition
{
    /// <summary>jsonl / events-dir / alma-ws</summary>
    public string Kind { get; init; } = "jsonl";
    /// <summary>jsonl 日志文件、events-dir 事件目录，或 alma-hooks 桥接事件目录</summary>
    public string? Path { get; init; }
    /// <summary>alma-ws 时从 api-spec.md 读端口</summary>
    public string? PortFile { get; init; }
}

public sealed class AgentHooksDefinition
{
    /// <summary>claude-settings / alma-hooks / dsh-cordis / opencode-plugin / reasonix-windows / none</summary>
    public string Kind { get; init; } = "none";
    public string? Root { get; init; }
    public string? ConfigPath { get; init; }
    public string? ScriptDir { get; init; }
    public string PluginDir { get; init; } = "yopet-hooks";
    public Dictionary<string, string> Events { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public string Event(string role, string fallback)
        => Events.TryGetValue(role, out var value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;
}
