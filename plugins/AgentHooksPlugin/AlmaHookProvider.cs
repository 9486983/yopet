using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using yopet.Sdk;

namespace AgentHooksPlugin;

/// <summary>
/// Alma Hook Provider —— 监听本机 Alma 桌面助手（也就是现在用的这个 Agent）。
///
/// Alma 的桌面端回合跑在 Go 侧，不走 Node 的 hooks 总线，
/// 所以 <c>~/.config/alma/hooks.json</c> 里的钩子只能看到 API/子任务发起的回合。
/// 真正覆盖全部回合的是 Alma 自己的实时通道：<c>ws://127.0.0.1:&lt;port&gt;/ws/threads</c>。
///
/// 这里直接连这条 WebSocket：
/// - <c>thread_generating</c> isGenerating=true → 开始工作动画
/// - <c>message_delta</c> text_append → 累积回复正文（按消息 id 分开存）
/// - <c>generation_completed</c> → 推一条气泡显示这条回复的正文，结束动画
/// </summary>
public class AlmaHookProvider : HookProviderBase
{
    public override string Id => "alma";
    public override string Name => "Alma";
    public override string Emoji => "✨";
    public override string Description => T("AlmaDesc");
    public override string ConfigPrefix => "alma_";

    /// <summary>长时间生成时不要一直挂着工作动画。</summary>
    protected override int WorkingIdleTimeoutMs => 120_000;

    private const string KeyEnabled = "_enabled";
    private const string KeyShowCommands = "_show_commands";
    private const string KeyMaxLength = "_max_length";
    private const string HookMarker = "alma-";
    private const int DefaultPort = 23001;
    private const int MaxBufferChars = 4000;

    private static readonly string Home =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static readonly string ApiSpecPath = Path.Combine(Home, ".config", "alma", "api-spec.md");
    private static readonly string HooksJson = Path.Combine(Home, ".config", "alma", "hooks.json");

    private readonly Dictionary<string, StringBuilder> _buffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ToolState> _tools = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _bufferLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private ClientWebSocket? _socket;
    private bool _generating;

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

        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(host, _cts.Token));
    }

    public override void Stop()
    {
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
    private static int ResolvePort()
    {
        try
        {
            if (File.Exists(ApiSpecPath))
            {
                foreach (var line in File.ReadLines(ApiSpecPath))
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
                    HandleGenerating(root);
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

    private void HandleGenerating(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data)) return;
        if (!data.TryGetProperty("isGenerating", out var flag)) return;

        if (flag.ValueKind == JsonValueKind.True)
        {
            if (_generating) return;
            _generating = true;
            StartWorking();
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
            StartWorking();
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

    /// <summary>早期版本往 hooks.json 写过三条钩子，启动时摘掉。</summary>
    private static void RemoveLegacyHooks()
    {
        if (!File.Exists(HooksJson)) return;

        var text = File.ReadAllText(HooksJson);
        if (!text.Contains(HookMarker, StringComparison.OrdinalIgnoreCase)) return;

        var root = JsonNode.Parse(text) as JsonObject;
        if (root?["hooks"] is not JsonObject hooks) return;

        foreach (var key in hooks.Select(kv => kv.Key).ToList())
        {
            if (hooks[key] is not JsonArray list) continue;

            for (var i = list.Count - 1; i >= 0; i--)
            {
                if (list[i]?["hooks"] is not JsonArray inner) continue;
                var ours = inner.Any(h =>
                    (h?["command"]?.GetValue<string>() ?? "")
                    .Contains(HookMarker, StringComparison.OrdinalIgnoreCase));
                if (ours) list.RemoveAt(i);
            }

            if (list.Count == 0) hooks.Remove(key);
        }

        File.WriteAllText(HooksJson, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
