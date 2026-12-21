using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using yopet.Sdk;

namespace AgentHooksPlugin;

/// <summary>
/// Alma Hook Provider —— 监听本机 Alma 桌面助手。
///
/// 事件来源有两种，按 agent-hooks.json 的 source.kind 决定：
/// <list type="bullet">
/// <item><b>alma-ws（默认，当前可靠）</b>：连 Alma 官方实时通道 <c>ws://127.0.0.1:&lt;port&gt;/ws/threads</c>；
/// <c>thread_generating</c> 开始、<c>message_delta</c> 工具气泡、<c>generation_completed</c> 结束。</item>
/// <item><b>alma-hooks 自动启用</b>：如果 Alma 的官方 Hooks 设置可用（事件 <c>chat.message.willSend</c> /
/// <c>tool.willExecute</c> / <c>chat.message.didReceive</c>，配置在 ~/.config/alma/hooks.json / REST API），
/// 就优先走 hooks：命令写事件文件到 source.path，由本 Provider 监听。
/// Alma 在 Windows 上用 <c>sh -c</c> 执行 hook 命令，PATH 里没有 sh（例如 Git 只挂了 Git\cmd）时跑不起来，
/// 这时自动退回 WebSocket 通道。</item>
/// </list>
/// </summary>
public class AlmaHookProvider : HookProviderBase
{
    public AlmaHookProvider(AgentHookDefinition def) : base(def) { }

    /// <summary>长时间生成时不要一直挂着工作动画。</summary>
    protected override int WorkingIdleTimeoutMs => 120_000;

    private const string KeyEnabled = "_enabled";
    private const string KeyShowCommands = "_show_commands";
    private const string KeyMaxLength = "_max_length";
    private const int DefaultPort = 23001;
    private const int MaxBufferChars = 4000;
    private const string HookCommandMarker = "yopet-hooks";
    private const string LegacyHookMarker = "alma-";

    // 路径全部来自 agent-hooks.json
    private string ApiSpecPath => AgentHookCatalog.ExpandPath(Def.Source.PortFile) ?? "";
    private string HooksConfigPath => AgentHookCatalog.ExpandPath(Def.Hooks.ConfigPath) ?? "";
    private string HooksEventsDir => AgentHookCatalog.ExpandPath(Def.Source.Path) ?? "";
    private string HooksScriptDir => Path.Combine(Path.GetDirectoryName(HooksConfigPath) ?? ".", "yopet-hooks");

    private readonly Dictionary<string, StringBuilder> _buffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ToolState> _tools = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _bufferLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private ClientWebSocket? _socket;
    private bool _generating;

    // hooks 事件来源（alma-hooks）
    private FileSystemWatcher? _hooksWatcher;
    private string? _hooksEventsDir;
    private bool _hooksRegistered;
    private string _hooksLastEventId = "";
    private readonly object _hooksProcessingLock = new();
    private readonly HashSet<string> _hooksProcessingFiles = new(StringComparer.OrdinalIgnoreCase);

    public override PluginConfigSection ConfigSection => new()
    {
        Key = $"agent_{Id}",
        Title = $"Agent: {Name}",
        Emoji = Emoji,
        Fields = new()
        {
            new()
            {
                Key = $"{ConfigPrefix}{KeyEnabled}",
                Label = T("EnabledLabel"),
                Type = PluginConfigFieldType.Boolean,
                DefaultValue = "true",
                Description = string.Format(T("EnabledDesc"), Name),
            },
            new()
            {
                Key = $"{ConfigPrefix}{KeyShowCommands}",
                Label = T("ShowCmdLabel"),
                Type = PluginConfigFieldType.Boolean,
                DefaultValue = "true",
                Description = T("ShowCmdDesc"),
            },
            new()
            {
                Key = $"{ConfigPrefix}{KeyMaxLength}",
                Label = T("MaxLengthLabel"),
                Type = PluginConfigFieldType.Number,
                DefaultValue = "150",
                MinValue = 30,
                MaxValue = 500,
                Description = T("MaxLengthDesc"),
            },
        },
    };

    public override void Start(IPluginHost host, IPluginScheduler scheduler)
    {
        base.Start(host, scheduler);

        // 早期版本装过 hooks.json，这里顺手清掉，避免留下无效钩子
        try { RemoveLegacyHooks(); } catch { }

        // 优先用 Alma 官方 Hooks 设置；不可用（例如 Windows 上 PATH 没有 sh）就退回官方实时通道
        if (TryStartAlmaHooks(host)) return;

        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(host, _cts.Token));
    }

    public override void Stop()
    {
        StopHooksWatcher();
        if (_hooksRegistered)
        {
            _hooksRegistered = false;
            try { Task.Run(() => UnregisterAlmaHooksAsync()).Wait(TimeSpan.FromSeconds(3)); } catch { }
        }

        try { _cts?.Cancel(); } catch { }
        try { _socket?.Abort(); } catch { }

        _cts?.Dispose();
        _cts = null;
        _loop = null;
        _socket = null;
        _generating = false;
        lock (_bufferLock)
        {
            _tools.Clear();
        }

        lock (_bufferLock)
        {
            _buffers.Clear();
            _tools.Clear();
        }

        base.Stop();
    }

    // ──────────────────────────────────────────────
    //  WebSocket 连接
    // ──────────────────────────────────────────────

    private async Task RunAsync(IPluginHost host, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                _socket = socket;

                var uri = new Uri($"ws://127.0.0.1:{ResolvePort()}/ws/threads");
                await socket.ConnectAsync(uri, ct);
                Logger?.Info($"[{Id}] 已连接 Alma 实时通道：{uri}");

                await ReceiveLoopAsync(host, socket, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Logger?.Debug($"[{Id}] 实时通断开: {ex.Message}");
            }

            if (ct.IsCancellationRequested) return;

            try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task ReceiveLoopAsync(IPluginHost host, ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        var message = new MemoryStream();

        while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (result.MessageType == WebSocketMessageType.Close) return;

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage) continue;

            var json = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            message.SetLength(0);

            if (json.Length > 0) HandleMessage(host, json);
        }
    }

    /// <summary>从 api-spec.md 里读 Alma 的实际端口，读不到就退回默认值。</summary>
    private int ResolvePort()
    {
        try
        {
            var apiSpecPath = ApiSpecPath;
            if (!string.IsNullOrEmpty(apiSpecPath) && File.Exists(apiSpecPath))
            {
                foreach (var line in File.ReadLines(apiSpecPath))
                {
                    var idx = line.IndexOf("localhost:", StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) continue;

                    var rest = line[(idx + "localhost:".Length)..].Trim();
                    var digits = new string(rest.TakeWhile(char.IsDigit).ToArray());
                    if (int.TryParse(digits, out var port) && port > 0) return port;
                }
            }
        }
        catch { }

        return DefaultPort;
    }

    // ──────────────────────────────────────────────
    //  事件处理
    // ──────────────────────────────────────────────

    private void HandleMessage(IPluginHost host, string json)
    {
        if (!_isRunning) return;
        if (host.GetConfig($"{ConfigPrefix}{KeyEnabled}") == "false") return;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeEl)) return;

            switch (typeEl.GetString())
            {
                case "generating_snapshot":
                    // 连上来时已经在生成中的会话，直接进工作状态
                    if (root.TryGetProperty("data", out var snap)
                        && snap.TryGetProperty("ids", out var ids)
                        && ids.ValueKind == JsonValueKind.Array
                        && ids.GetArrayLength() > 0)
                    {
                        _generating = true;
                        StartWorking();
                    }
                    break;

                case "thread_generating":
                    HandleGenerating(host, root);
                    break;

                case "message_delta":
                    HandleDelta(root);
                    break;

                case "message_updated":
                    HandleMessageUpdated(root);
                    break;

                case "generation_completed":
                    HandleCompleted(host, root);
                    break;
            }
        }
        catch (Exception ex)
        {
            Logger?.Debug($"[{Id}] 事件解析失败: {ex.Message}");
        }
    }

    private void HandleGenerating(IPluginHost host, JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data)) return;
        if (!data.TryGetProperty("isGenerating", out var flag)) return;

        if (flag.ValueKind == JsonValueKind.True)
        {
            if (_generating) return;
            _generating = true;
            // 任务真正的开始时刻：工作动画 + 一条「开始工作」提示（不再等到 generation_completed 才有气泡）
            DispatchEvent(host, "session_start", Name, T("StartWork"), 2500);
        }
        else if (!_generating)
        {
            StopWorking();
        }
    }

    private void HandleDelta(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data)) return;
        if (!data.TryGetProperty("messageId", out var idEl)) return;
        if (!data.TryGetProperty("deltas", out var deltas) || deltas.ValueKind != JsonValueKind.Array) return;

        var messageId = idEl.GetString();
        if (string.IsNullOrEmpty(messageId)) return;

        var emits = new List<string>();

        lock (_bufferLock)
        {
            if (!_buffers.TryGetValue(messageId, out var sb))
            {
                sb = new StringBuilder();
                _buffers[messageId] = sb;
            }

            foreach (var delta in deltas.EnumerateArray())
            {
                if (!delta.TryGetProperty("type", out var t)) continue;

                switch (t.GetString())
                {
                    case "part_add":
                        TrackToolStart(messageId, delta);
                        break;

                    case "tool_input_append":
                        TrackToolInput(messageId, delta);
                        break;

                    case "tool_output_set":
                    case "tool_output_streaming":
                        if (FormatTool(messageId, delta) is { Length: > 0 } toolText)
                            emits.Add(toolText);
                        break;
                }
            }
        }

        if (!_generating)
        {
            _generating = true;
            // 没收到 thread_generating 时由首个 delta 兜底：同样补一条开始提示
            if (Host is { } h)
                DispatchEvent(h, "session_start", Name, T("StartWork"), 2500);
        }

        foreach (var text in emits)
        {
            DispatchEvent(Host!, "bash", Name, text, 4000);
            Logger?.Info($"[{Id}] 工具：{text}");
        }
    }

    /// <summary>
    /// message_updated 带的是完整 parts，只取 type=text 的正文，
    /// 这样气泡里不会混进 reasoning（流式 text_append 分不清哪段是思考）。
    /// </summary>
    private void HandleMessageUpdated(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data)) return;
        if (!data.TryGetProperty("id", out var idEl)) return;
        if (!data.TryGetProperty("message", out var message)) return;

        var messageId = idEl.GetString();
        if (string.IsNullOrEmpty(messageId)) return;

        if (message.TryGetProperty("role", out var roleEl)
            && !string.Equals(roleEl.GetString(), "assistant", StringComparison.OrdinalIgnoreCase))
            return;

        if (!message.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array) return;

        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (!part.TryGetProperty("type", out var typeEl)) continue;
            if (!string.Equals(typeEl.GetString(), "text", StringComparison.OrdinalIgnoreCase)) continue;
            if (part.TryGetProperty("text", out var textEl) && textEl.GetString() is { Length: > 0 } piece)
                sb.Append(piece).Append(' ');
        }

        if (sb.Length == 0) return;

        lock (_bufferLock)
        {
            var trimmed = sb.ToString().Trim();
            _buffers[messageId] = new StringBuilder(trimmed.Length > MaxBufferChars ? trimmed[..MaxBufferChars] : trimmed);
        }
    }

    private void HandleCompleted(IPluginHost host, JsonElement root)
    {
        string? text = null;

        if (root.TryGetProperty("data", out var data)
            && data.TryGetProperty("assistantMessageId", out var idEl))
        {
            var messageId = idEl.GetString();
            if (!string.IsNullOrEmpty(messageId))
            {
                lock (_bufferLock)
                {
                    if (_buffers.TryGetValue(messageId, out var sb))
                    {
                        text = sb.ToString();
                        _buffers.Remove(messageId);
                    }
                }
            }
        }

        _generating = false;
        lock (_bufferLock)
        {
            _tools.Clear();
        }

        var body = string.IsNullOrWhiteSpace(text) ? T("WorkDone") : Truncate(text!, ReadMaxLength(host));
        DispatchEvent(host, "stop", Name, body, 6000);
        Logger?.Info($"[{Id}] 推送 Alma 回复：{body}");
    }

    // ──────────────────────────────────────────────
    //  工具调用气泡
    // ──────────────────────────────────────────────

    private sealed class ToolState
    {
        public string Name = "";
        public Dictionary<string, StringBuilder> Inputs = new(StringComparer.OrdinalIgnoreCase);
        public bool Emitted;
    }

    private static string ToolKey(string messageId, JsonElement delta)
    {
        var index = delta.TryGetProperty("partIndex", out var p) && p.TryGetInt32(out var i) ? i : -1;
        return messageId + "#" + index;
    }

    private void TrackToolStart(string messageId, JsonElement delta)
    {
        if (!delta.TryGetProperty("part", out var part)) return;
        if (!part.TryGetProperty("type", out var typeEl)) return;

        var type = typeEl.GetString() ?? "";
        if (!type.StartsWith("tool-", StringComparison.OrdinalIgnoreCase)) return;

        _tools[ToolKey(messageId, delta)] = new ToolState { Name = type[5..] };
    }

    private void TrackToolInput(string messageId, JsonElement delta)
    {
        var key = ToolKey(messageId, delta);
        if (!_tools.TryGetValue(key, out var state)) return;

        var inputKey = delta.TryGetProperty("inputKey", out var k) ? k.GetString() : null;
        var text = delta.TryGetProperty("text", out var t) ? t.GetString() : null;
        if (string.IsNullOrEmpty(inputKey) || string.IsNullOrEmpty(text)) return;

        if (!state.Inputs.TryGetValue(inputKey!, out var sb))
        {
            sb = new StringBuilder();
            state.Inputs[inputKey!] = sb;
        }

        if (sb.Length < 300) sb.Append(text);
    }

    private string? FormatTool(string messageId, JsonElement delta)
    {
        var key = ToolKey(messageId, delta);
        if (!_tools.TryGetValue(key, out var state) || state.Emitted) return null;

        state.Emitted = true;

        var detail = state.Inputs.TryGetValue("description", out var desc) && desc.Length > 0
            ? desc.ToString()
            : state.Inputs.TryGetValue("command", out var cmd) && cmd.Length > 0
                ? cmd.ToString()
                : state.Inputs.Values.FirstOrDefault(v => v.Length > 0)?.ToString() ?? "";

        detail = Truncate(detail, 60);
        return string.IsNullOrWhiteSpace(detail) ? $"🔧 {state.Name}" : $"🔧 {state.Name} · {detail}";
    }

    private int ReadMaxLength(IPluginHost host)
    {
        var raw = host.GetConfig($"{ConfigPrefix}{KeyMaxLength}");
        return int.TryParse(raw, out var v) ? Math.Clamp(v, 30, 500) : 150;
    }

    private static string Truncate(string text, int max)
    {
        var flat = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        while (flat.Contains("  ")) flat = flat.Replace("  ", " ");
        return flat.Length <= max ? flat : flat[..max] + "…";
    }

    // ──────────────────────────────────────────────
    //  Alma 官方 Hooks（hooks.json / REST API）
    // ──────────────────────────────────────────────

    /// <summary>尝试用 Alma 官方 hooks 设置（事件与路径取自 agent-hooks.json）；成功返回 true 并监听事件目录。</summary>
    private bool TryStartAlmaHooks(IPluginHost host)
    {
        if (!string.Equals(Def.Hooks.Kind, "alma-hooks", StringComparison.OrdinalIgnoreCase)) return false;

        // Alma 通过 `sh -c` 执行 hook 命令；Windows 上 PATH 里没有 sh 时钩子不会执行 → 退回 WebSocket
        if (!AgentHubPlugin.Modules.CliLocator.CommandExists("sh"))
        {
            Logger?.Info($"[{Id}] PATH 中没有 sh，Alma hooks 无法执行命令，改用实时通道 WebSocket");
            return false;
        }
        if (!AgentHubPlugin.Modules.CliLocator.CommandExists("node"))
        {
            Logger?.Info($"[{Id}] PATH 中没有 node，跳过 Alma hooks，改用实时通道 WebSocket");
            return false;
        }

        try
        {
            var eventsDir = HooksEventsDir;
            if (string.IsNullOrEmpty(eventsDir)) return false;

            var scriptPath = EnsureAlmaBridgeScript();
            Directory.CreateDirectory(eventsDir);
            _hooksEventsDir = eventsDir;

            if (!Task.Run(() => RegisterAlmaHooksAsync(scriptPath)).Wait(TimeSpan.FromSeconds(4)))
            {
                Logger?.Warn($"[{Id}] 注册 Alma hooks 超时，改用实时通道 WebSocket");
                return false;
            }
            if (!_hooksRegistered)
            {
                Logger?.Info($"[{Id}] Alma hooks 注册失败，改用实时通道 WebSocket");
                return false;
            }

            ScanExistingHooksEvents();
            _hooksWatcher = new FileSystemWatcher(eventsDir, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true,
            };
            _hooksWatcher.Created += (_, e) => OnHookEventFile(e.FullPath, host);
            _hooksWatcher.Changed += (_, e) => OnHookEventFile(e.FullPath, host);
            Logger?.Info($"[{Id}] 已启用 Alma 官方 hooks 监测（事件目录 {eventsDir}）");
            return true;
        }
        catch (Exception ex)
        {
            Logger?.Warn($"[{Id}] 启用 Alma hooks 失败，改用实时通道 WebSocket: {ex.Message}");
            return false;
        }
    }

    private void StopHooksWatcher()
    {
        if (_hooksWatcher != null)
        {
            try
            {
                _hooksWatcher.EnableRaisingEvents = false;
                _hooksWatcher.Dispose();
            }
            catch { }
            _hooksWatcher = null;
        }
        _hooksEventsDir = null;
        _hooksLastEventId = "";
        lock (_hooksProcessingLock)
        {
            _hooksProcessingFiles.Clear();
        }
    }

    private string EnsureAlmaBridgeScript()
    {
        Directory.CreateDirectory(HooksScriptDir);
        var scriptPath = Path.Combine(HooksScriptDir, "alma-hook.mjs");
        var script = AlmaBridgeScript.Replace("{{EVENTS_DIR_JSON}}", JsonSerializer.Serialize(HooksEventsDir));
        if (!File.Exists(scriptPath) || File.ReadAllText(scriptPath, Encoding.UTF8) != script)
            File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
        return scriptPath;
    }

    private string HookApiUrl() => $"http://127.0.0.1:{ResolvePort()}/api/hooks";

    private static string BuildHookCommand(string scriptPath, string role) => $"node \"{scriptPath}\" {role}";

    /// <summary>把三条 hook 规则合并进 Alma 的 hooks 配置（保留用户自己的条目；带 yopet-hooks 标记的旧条目先摘掉）。</summary>
    private async Task RegisterAlmaHooksAsync(string scriptPath)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var url = HookApiUrl();
        var getJson = await http.GetStringAsync(url).ConfigureAwait(false);
        var getRoot = JsonNode.Parse(getJson) as JsonObject ?? new JsonObject();
        var config = getRoot["config"] as JsonObject ?? getRoot;
        var hooks = config["hooks"] as JsonObject ?? new JsonObject();
        config["hooks"] = hooks;

        foreach (var role in new[] { "start", "tool", "end" })
        {
            var eventName = Def.Hooks.Event(role, role switch
            {
                "start" => "chat.message.willSend",
                "tool" => "tool.willExecute",
                _ => "chat.message.didReceive",
            });

            var rules = hooks[eventName] as JsonArray ?? new JsonArray();
            hooks[eventName] = rules;

            for (var i = rules.Count - 1; i >= 0; i--)
            {
                if (IsOurRule(rules[i])) rules.RemoveAt(i);
            }

            rules.Add(new JsonObject
            {
                ["hooks"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "command",
                        ["command"] = BuildHookCommand(scriptPath, role),
                        ["timeout"] = 5000,
                        ["enabled"] = true,
                    }
                }
            });
        }

        var body = new JsonObject { ["config"] = config };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.PutAsync(url, content).ConfigureAwait(false);
        _hooksRegistered = response.IsSuccessStatusCode;
    }

    private async Task UnregisterAlmaHooksAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var url = HookApiUrl();
        var getJson = await http.GetStringAsync(url).ConfigureAwait(false);
        var getRoot = JsonNode.Parse(getJson) as JsonObject ?? new JsonObject();
        var config = getRoot["config"] as JsonObject ?? getRoot;
        if (config["hooks"] is not JsonObject hooks) return;

        foreach (var key in hooks.Select(kv => kv.Key).ToList())
        {
            if (hooks[key] is not JsonArray rules) continue;
            for (var i = rules.Count - 1; i >= 0; i--)
            {
                if (IsOurRule(rules[i])) rules.RemoveAt(i);
            }
            if (rules.Count == 0) hooks.Remove(key);
        }

        var body = new JsonObject { ["config"] = config };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        await http.PutAsync(url, content).ConfigureAwait(false);
    }

    private static bool IsOurRule(JsonNode? rule)
    {
        if (rule?["hooks"] is not JsonArray inner) return false;
        return inner.Any(h => (h?["command"]?.GetValue<string>() ?? "")
            .Contains(HookCommandMarker, StringComparison.OrdinalIgnoreCase));
    }

    private void ScanExistingHooksEvents()
    {
        try
        {
            var dir = _hooksEventsDir;
            if (dir == null || !Directory.Exists(dir)) return;

            var cutoff = DateTime.UtcNow.AddMinutes(-30);
            foreach (var old in Directory.GetFiles(dir, "*.json"))
            {
                try { if (File.GetLastWriteTimeUtc(old) < cutoff) File.Delete(old); } catch { }
            }

            var files = Directory.GetFiles(dir, "*.json").OrderBy(f => f).ToList();
            if (files.Count == 0) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(files[^1]));
            if (doc.RootElement.TryGetProperty("id", out var idEl)) _hooksLastEventId = idEl.GetString() ?? "";
        }
        catch { }
    }

    private void OnHookEventFile(string fullPath, IPluginHost host)
    {
        lock (_hooksProcessingLock)
        {
            if (!_hooksProcessingFiles.Add(fullPath)) return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120);
                string? content = null;
                for (var i = 0; i < 3; i++)
                {
                    try { content = File.ReadAllText(fullPath); break; }
                    catch (IOException) { await Task.Delay(80 * (i + 1)); }
                }
                if (content == null) return;

                using var doc = JsonDocument.Parse(content);
                var root = doc.RootElement;
                var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                var type = root.TryGetProperty("type", out var tyEl) ? tyEl.GetString() ?? "" : "";
                var text = root.TryGetProperty("content", out var coEl) ? coEl.GetString() ?? "" : "";

                if (string.IsNullOrEmpty(id) || id == _hooksLastEventId) return;
                _hooksLastEventId = id;

                var showCommands = host.GetConfig($"{ConfigPrefix}{KeyShowCommands}") != "false";
                switch (type)
                {
                    case "session_start":
                        DispatchEvent(host, type, Name, T("StartWork"), 2500);
                        break;
                    case "stop":
                        DispatchEvent(host, "stop", Name,
                            string.IsNullOrWhiteSpace(text) ? T("WorkDone") : Truncate(text, ReadMaxLength(host)),
                            6000);
                        break;
                    case "bash":
                    case "file":
                        if (!showCommands || string.IsNullOrWhiteSpace(text)) break;
                        DispatchEvent(host, type, Name, Truncate(text, 90), 4000);
                        break;
                }
            }
            catch { }
            finally
            {
                lock (_hooksProcessingLock)
                {
                    _hooksProcessingFiles.Remove(fullPath);
                }
            }
        });
    }

    /// <summary>早期版本往 hooks.json 写过带 "alma-" 的钩子（没有 yopet-hooks 标记），启动时摘掉。</summary>
    private void RemoveLegacyHooks()
    {
        var path = HooksConfigPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

        var text = File.ReadAllText(path);
        if (!text.Contains(LegacyHookMarker, StringComparison.OrdinalIgnoreCase)) return;

        var root = JsonNode.Parse(text) as JsonObject;
        if (root?["hooks"] is not JsonObject hooks) return;

        var changed = false;
        foreach (var key in hooks.Select(kv => kv.Key).ToList())
        {
            if (hooks[key] is not JsonArray list) continue;

            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (list[i]?["hooks"] is not JsonArray inner) continue;
                var legacy = inner.Any(h =>
                {
                    var command = h?["command"]?.GetValue<string>() ?? "";
                    return command.Contains(LegacyHookMarker, StringComparison.OrdinalIgnoreCase)
                        && !command.Contains(HookCommandMarker, StringComparison.OrdinalIgnoreCase);
                });
                if (legacy)
                {
                    list.RemoveAt(i);
                    changed = true;
                }
            }

            if (list.Count == 0)
            {
                hooks.Remove(key);
                changed = true;
            }
        }

        if (changed)
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    // ===================================================================
    //  Alma hooks 桥接脚本（写进 ~/.config/alma/yopet-hooks/alma-hook.mjs）
    // ===================================================================

    private const string AlmaBridgeScript = """
// yopet-hooks bridge for Alma — auto-installed by yopet (AgentHub). Do not edit: yopet overwrites this file.
// Alma runs the registered command through `sh -c` and passes {hook, input, matcher} on stdin;
// we translate it into a small event file under the events dir watched by the yopet AlmaHookProvider.
import { mkdirSync, readFileSync, writeFileSync, renameSync } from 'node:fs'
import { join } from 'node:path'
import { randomUUID } from 'node:crypto'

const EVENTS_DIR = {{EVENTS_DIR_JSON}}
const role = process.argv[2] ?? ''
const MAX_TEXT = 500

function oneLine(value) {
  return String(value ?? '').replace(/[\r\n\t]+/g, ' ').trim()
}

function emit(type, content) {
  try {
    mkdirSync(EVENTS_DIR, { recursive: true })
    let text = oneLine(content)
    if (text.length > MAX_TEXT) text = text.slice(0, MAX_TEXT) + '...'
    const now = Date.now()
    const id = randomUUID()
    const file = join(EVENTS_DIR, `${now}_${id.slice(0, 8)}.json`)
    const tmp = file + '.tmp'
    writeFileSync(tmp, JSON.stringify({
      id,
      timestamp: new Date(now).toISOString(),
      assistant: 'alma',
      type,
      content: text,
    }), 'utf8')
    renameSync(tmp, file)
  } catch {}
}

function textOf(value) {
  try {
    if (typeof value === 'string') return value
    if (Array.isArray(value)) {
      return value
        .filter(block => block && (typeof block === 'string' || (block.type === 'text' && typeof block.text === 'string')))
        .map(block => typeof block === 'string' ? block : block.text)
        .join('\n')
    }
    if (value && typeof value === 'object' && typeof value.text === 'string') return value.text
  } catch {}
  return ''
}

let raw = ''
try { raw = readFileSync(0, 'utf8') } catch {}
let envelope = null
try { envelope = raw.trim() ? JSON.parse(raw) : null } catch {}
const input = envelope?.input ?? {}

const SHELL_TOOL = /^(bash|pwsh|powershell|shell|terminal|run_command|execute|cmd|bash_local|pwsh_local)$/i
const FILE_TOOL = /(write|edit|replace|create|delete|move|copy|patch|apply|upload)/i

if (role === 'start') {
  emit('session_start', '')
} else if (role === 'tool') {
  const tool = String(input.tool ?? input.toolName ?? input.name ?? '')
  let args = input.args ?? input.arguments ?? {}
  if (typeof args === 'string') {
    try { args = JSON.parse(args) } catch { args = {} }
  }
  if (SHELL_TOOL.test(tool)) {
    const detail = args.command || args.cmd || args.script || args.description || ''
    if (detail) emit('bash', `🔧 ${tool} · ${detail}`)
  } else if (FILE_TOOL.test(tool)) {
    const file = args.file_path || args.path || args.filePath || args.target_file || args.file || ''
    if (file) emit('file', `🔧 ${tool} · ${file}`)
  }
} else if (role === 'end') {
  const text = textOf(input.response?.content) || textOf(input.message?.content) || textOf(input.content)
  emit('stop', text)
}
""";
}
