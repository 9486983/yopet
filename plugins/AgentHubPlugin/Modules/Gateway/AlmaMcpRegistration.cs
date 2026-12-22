using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using yopet.Sdk;

namespace AgentHubPlugin.Modules;

/// <summary>
/// 把 yopet 的 MCP 端点登记到 Alma 的 MCP 配置（<c>~/.config/alma/mcp.json</c>）：
/// Alma 的「MCP 设置」只读取自己的 mcp.json / 插件 mcp.json，不会自动发现本机 HTTP MCP 服务。
/// 这里只维护 <c>mcpServers.yopet</c> 一项，其它服务器与字段原样保留；Alma 配置目录不存在时跳过。
/// 写入配置后若 Alma 正在运行，会调用它的 REST API 触发 MCP 客户端刷新（立即可见/可调用）。
/// </summary>
internal static partial class AlmaMcpRegistration
{
    public const string ServerName = "yopet";
    public const string Transport = "streamable-http";

    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    [GeneratedRegex(@"https?://(?:localhost|127\.0\.0\.1):\d+", RegexOptions.IgnoreCase)]
    private static partial Regex ApiBaseUrlRegex();

    public static string ConfigDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "alma");

    public static string ConfigPath => Path.Combine(ConfigDirectory, "mcp.json");

    public static string EndpointFor(int port) => $"http://127.0.0.1:{port}/mcp";

    /// <summary>
    /// 把 yopet 项合并进 mcp.json 文本，返回是否有变化与新的 JSON 文本。
    /// 现有 JSON 非法（或 mcpServers 不是对象）时返回 <c>(false, null)</c>，由调用方跳过写入，绝不覆盖用户配置。
    /// </summary>
    public static (bool Changed, string? Json) Merge(string? existingJson, int port)
    {
        JsonObject root;
        if (string.IsNullOrWhiteSpace(existingJson))
        {
            root = new JsonObject();
        }
        else
        {
            try
            {
                if (JsonNode.Parse(existingJson) is not JsonObject parsed)
                    return (false, null);
                root = parsed;
            }
            catch (JsonException)
            {
                return (false, null);
            }
        }

        var servers = root["mcpServers"] as JsonObject;
        if (servers is null)
        {
            if (root["mcpServers"] is not null)
                return (false, null);
            servers = new JsonObject();
            root["mcpServers"] = servers;
        }

        var endpoint = EndpointFor(port);
        var entry = servers[ServerName] as JsonObject;
        if (entry is null)
        {
            entry = new JsonObject();
            servers[ServerName] = entry;
        }

        var changed = false;
        if (!string.Equals(ReadString(entry["url"]), endpoint, StringComparison.Ordinal))
        {
            entry["url"] = endpoint;
            changed = true;
        }
        if (!string.Equals(ReadString(entry["transport"]), Transport, StringComparison.Ordinal))
        {
            entry["transport"] = Transport;
            changed = true;
        }

        // 同名旧项若是 stdio 配置，清掉 command 相关字段，避免 Alma 继续按 command 启动
        foreach (var key in new[] { "command", "args", "env" })
        {
            if (entry.Remove(key)) changed = true;
        }

        return changed
            ? (true, root.ToJsonString(IndentedJson))
            : (false, existingJson ?? root.ToJsonString(IndentedJson));
    }

    /// <summary>同步 Alma 配置，并在 Alma 运行时通知其刷新 MCP 客户端。不会抛出异常。</summary>
    public static async Task SyncAsync(int port, IPluginLogger? log = null, CancellationToken cancellationToken = default)
    {
        var directory = ConfigDirectory;
        if (!Directory.Exists(directory)) return;

        var result = SyncConfigFile(port, log);
        if (result is null) return; // 现有配置损坏：保留现场，不贸然改动，也不通知 Alma

        var baseUrl = ResolveAlmaApiBaseUrl(directory);
        if (baseUrl is null) return;

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var payload = new JsonObject
            {
                ["name"] = ServerName,
                ["config"] = new JsonObject
                {
                    ["url"] = EndpointFor(port),
                    ["transport"] = Transport,
                },
            }.ToJsonString();

            using var putContent = new StringContent(payload, Encoding.UTF8, "application/json");
            using var put = await http
                .PutAsync($"{baseUrl}/api/mcp-servers/{ServerName}", putContent, cancellationToken)
                .ConfigureAwait(false);

            if (put.StatusCode == HttpStatusCode.NotFound)
            {
                using var postContent = new StringContent(payload, Encoding.UTF8, "application/json");
                using var post = await http
                    .PostAsync($"{baseUrl}/api/mcp-servers", postContent, cancellationToken)
                    .ConfigureAwait(false);
                if (!post.IsSuccessStatusCode && result == true)
                    log?.Warn($"Alma MCP 配置已写入，但通知 Alma 刷新失败: HTTP {(int)post.StatusCode}");
            }
            else if (!put.IsSuccessStatusCode && result == true)
            {
                log?.Warn($"Alma MCP 配置已写入，但通知 Alma 刷新失败: HTTP {(int)put.StatusCode}");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            // Alma 没开 / 端口未监听：下次 Alma 启动会直接读取已写好的 mcp.json
            log?.Debug($"Alma API 不可达，MCP 登记将在 Alma 下次启动时生效: {ex.Message}");
        }
    }

    /// <summary>更新 mcp.json：true=有变更，false=已是目标配置，null=读取/解析/写入失败（调用方应停止）。</summary>
    private static bool? SyncConfigFile(int port, IPluginLogger? log)
    {
        var path = ConfigPath;
        string? original = null;
        try
        {
            if (File.Exists(path))
                original = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            log?.Warn($"读取 Alma MCP 配置失败: {ex.Message}");
            return null;
        }

        var (changed, json) = Merge(original, port);
        if (json is null)
        {
            log?.Warn($"Alma MCP 配置不是合法 JSON（{path}），已跳过自动登记");
            return null;
        }
        if (!changed) return false;

        try
        {
            if (File.Exists(path))
            {
                try { File.Copy(path, path + ".yopet.bak", overwrite: true); }
                catch { /* 备份失败不阻断写入 */ }
            }
            File.WriteAllText(path, json, new UTF8Encoding(false));
            log?.Info($"已把 yopet MCP 端点登记到 Alma（{ConfigPath}）: {EndpointFor(port)}");
            return true;
        }
        catch (Exception ex)
        {
            log?.Warn($"写入 Alma MCP 配置失败: {ex.Message}");
            return null;
        }
    }

    private static string? ResolveAlmaApiBaseUrl(string directory)
    {
        try
        {
            var specPath = Path.Combine(directory, "api-spec.md");
            if (File.Exists(specPath))
            {
                var match = ApiBaseUrlRegex().Match(File.ReadAllText(specPath, Encoding.UTF8));
                if (match.Success)
                    return match.Value.Replace("localhost", "127.0.0.1", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
            // 读取 api-spec.md 失败时使用默认端口
        }

        return "http://127.0.0.1:23001";
    }

    private static string? ReadString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
