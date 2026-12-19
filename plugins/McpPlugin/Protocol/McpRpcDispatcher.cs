using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpPlugin.Tools;
using yopet.Sdk;

namespace McpPlugin.Protocol;

/// <summary>
/// MCP JSON-RPC 2.0 协议层（Streamable HTTP，无状态）——
/// 处理 initialize / ping / tools/list / tools/call 与通知，不关心具体业务工具。
/// </summary>
internal sealed class McpRpcDispatcher
{
    private const string DefaultProtocolVersion = "2025-03-26";

    private static readonly HashSet<string> SupportedProtocolVersions = new(StringComparer.Ordinal)
    {
        "2024-11-05",
        "2025-03-26",
        "2025-06-18",
        "2025-11-25",
    };

    private readonly IReadOnlyList<IMcpTool> _tools;
    private readonly Dictionary<string, IMcpTool> _toolsByName;
    private readonly IPluginLogger _logger;

    public McpRpcDispatcher(IReadOnlyList<IMcpTool> tools, IPluginLogger logger)
    {
        _tools = tools;
        _logger = logger;
        _toolsByName = tools.ToDictionary(tool => tool.Name, StringComparer.Ordinal);
    }

    /// <summary>处理一条 JSON-RPC 请求或批量请求；纯通知返回 null（HTTP 层回 202）。</summary>
    public async Task<string?> HandleAsync(byte[] body, CancellationToken cancellationToken)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(Encoding.UTF8.GetString(body));
        }
        catch (JsonException ex)
        {
            return Error(null, -32700, $"Parse error: {ex.Message}");
        }

        if (root is JsonArray batch)
        {
            var responses = new JsonArray();
            foreach (var item in batch)
            {
                if (item is not JsonObject request)
                {
                    responses.Add(JsonNode.Parse(Error(null, -32600, "Invalid Request")));
                    continue;
                }

                var response = await HandleObjectAsync(request, cancellationToken);
                if (response is not null)
                    responses.Add(JsonNode.Parse(response));
            }

            return responses.Count == 0 ? null : responses.ToJsonString();
        }

        return root is JsonObject single
            ? await HandleObjectAsync(single, cancellationToken)
            : Error(null, -32600, "Invalid Request");
    }

    private async Task<string?> HandleObjectAsync(JsonObject request, CancellationToken cancellationToken)
    {
        var hasId = request.TryGetPropertyValue("id", out var idNode);
        var id = hasId ? idNode?.DeepClone() : null;

        var method = JsonToolHelpers.GetString(request["method"]);
        if (string.IsNullOrWhiteSpace(method))
            return hasId ? Error(id, -32600, "Invalid Request") : null;

        // 通知（无 id）：处理 initialized 等；不返回响应体
        if (!hasId)
            return null;

        try
        {
            return method switch
            {
                "initialize" => Response(id, HandleInitialize(request["params"] as JsonObject)),
                "ping" => Response(id, new JsonObject()),
                "tools/list" => Response(id, HandleToolsList()),
                "tools/call" => await HandleToolsCallAsync(id, request["params"] as JsonObject, cancellationToken),
                _ => Error(id, -32601, $"Method not found: {method}"),
            };
        }
        catch (Exception ex)
        {
            _logger.Warn($"[MCP] 处理 {method} 失败: {ex.Message}");
            return Error(id, -32603, ex.Message);
        }
    }

    private static JsonObject HandleInitialize(JsonObject? parameters)
    {
        var requested = JsonToolHelpers.GetString(parameters?["protocolVersion"]);
        var version = requested is not null && SupportedProtocolVersions.Contains(requested)
            ? requested
            : DefaultProtocolVersion;

        return new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "yopet-mcp",
                ["version"] = "1.0.0",
            },
            ["instructions"] =
                "yopet plugin gateway. Call list_plugins to enumerate loaded plugins, list_actions to discover plugin Actions, then invoke_action {plugin, action, arguments} to call any Action.",
        };
    }

    private JsonObject HandleToolsList()
    {
        var tools = new JsonArray();
        foreach (var tool in _tools)
        {
            tools.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.CreateInputSchema(),
            });
        }

        return new JsonObject { ["tools"] = tools };
    }

    private async Task<string> HandleToolsCallAsync(
        JsonNode? id, JsonObject? parameters, CancellationToken cancellationToken)
    {
        var name = JsonToolHelpers.GetString(parameters?["name"]);
        if (string.IsNullOrWhiteSpace(name))
            return Error(id, -32602, "Missing tool name");

        if (!_toolsByName.TryGetValue(name, out var tool))
            return Error(id, -32602, $"Unknown tool: {name}");

        var arguments = parameters?["arguments"] as JsonObject ?? new JsonObject();
        _logger.Info($"[MCP] tools/call {name}");
        var result = await tool.CallAsync(arguments, cancellationToken);

        var content = new JsonArray();
        content.Add(new JsonObject
        {
            ["type"] = "text",
            ["text"] = result.Text,
        });

        return Response(id, new JsonObject
        {
            ["content"] = content,
            ["isError"] = result.IsError,
        });
    }

    private static string Response(JsonNode? id, JsonNode result)
    {
        var payload = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["result"] = result,
        };
        payload["id"] = id?.DeepClone();
        return payload.ToJsonString();
    }

    private static string Error(JsonNode? id, int code, string message)
    {
        var payload = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
            },
        };
        payload["id"] = id?.DeepClone();
        return payload.ToJsonString();
    }
}
