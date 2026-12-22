using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpPlugin.Protocol;
using McpPlugin.Tools;
using Xunit;
using yopet.Sdk;

namespace yopet.Tests;

/// <summary>MCP 协议层与插件目录工具的回归测试（不启动真实网络端口）。</summary>
public class McpProtocolTests
{
    private sealed class FakeCatalog : IPluginCatalog
    {
        public List<(string Action, string? Plugin, IReadOnlyDictionary<string, string?>? Arguments)> Calls { get; } = [];

        public IReadOnlyList<PluginDescriptor> GetPlugins() =>
        [
            new("AutoShutdownPlugin", "定时关机", "1.0.0", "定时关机插件", true, null, 2),
        ];

        public IReadOnlyList<PluginActionDescriptor> GetActions(string? plugin = null) =>
        [
            new(
                "AutoShutdownPlugin",
                "定时关机",
                "set_shutdown",
                "设置定时关机",
                "设置 N 分钟后自动关机",
                "api",
                "",
                "",
                true,
                [new PluginActionParameter("minutes", "integer", "分钟数", true)]),
        ];

        public Task<PluginActionResult> InvokeActionAsync(
            string action,
            string? plugin = null,
            IReadOnlyDictionary<string, string?>? arguments = null,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((action, plugin, arguments));
            return Task.FromResult(new PluginActionResult(true, "已设置定时关机：5 分钟后"));
        }
    }

    private static McpRpcDispatcher CreateDispatcher(FakeCatalog catalog) =>
        new(PluginCatalogTools.CreateDefault(catalog), NullPluginLogger.Instance);

    private static async Task<JsonNode?> Rpc(
        McpRpcDispatcher dispatcher, string method, object? parameters = null, int? id = 1)
    {
        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
        };
        if (id is { } requestId) request["id"] = requestId;
        if (parameters is not null)
            request["params"] = JsonSerializer.SerializeToNode(parameters);

        var response = await dispatcher.HandleAsync(
            Encoding.UTF8.GetBytes(request.ToJsonString()), CancellationToken.None);
        return response is null ? null : JsonNode.Parse(response);
    }

    [Fact]
    public async Task Initialize_negotiates_protocol_and_advertises_tools_capability()
    {
        var dispatcher = CreateDispatcher(new FakeCatalog());
        var response = await Rpc(dispatcher, "initialize", new
        {
            protocolVersion = "2025-06-18",
            capabilities = new { },
            clientInfo = new { name = "test", version = "1.0" },
        });

        var result = response?["result"];
        Assert.Equal("2025-06-18", result?["protocolVersion"]?.GetValue<string>());
        Assert.NotNull(result?["capabilities"]?["tools"]);
        Assert.Equal("yopet-mcp", result?["serverInfo"]?["name"]?.GetValue<string>());
    }

    [Fact]
    public async Task Notification_without_id_returns_no_response_body()
    {
        var dispatcher = CreateDispatcher(new FakeCatalog());
        var response = await Rpc(dispatcher, "notifications/initialized", id: null);
        Assert.Null(response);
    }

    [Fact]
    public async Task Tools_list_exposes_catalog_tools_with_schema()
    {
        var dispatcher = CreateDispatcher(new FakeCatalog());
        var response = await Rpc(dispatcher, "tools/list", new { });
        var tools = response?["result"]?["tools"]?.AsArray();

        Assert.NotNull(tools);
        var names = tools!.Select(tool => tool?["name"]?.GetValue<string>() ?? "").ToArray();
        Assert.Equal(new[] { "list_plugins", "list_actions", "invoke_action" }, names);

        var invoke = tools.Single(tool => tool?["name"]?.GetValue<string>() == "invoke_action");
        Assert.Equal("action", invoke?["inputSchema"]?["required"]?[0]?.GetValue<string>());
    }

    [Fact]
    public async Task List_plugins_returns_catalog_snapshot_as_text_content()
    {
        var dispatcher = CreateDispatcher(new FakeCatalog());
        var response = await Rpc(dispatcher, "tools/call", new
        {
            name = "list_plugins",
            arguments = new { },
        });

        var result = response?["result"];
        Assert.False(result?["isError"]?.GetValue<bool>() ?? true);
        var text = result?["content"]?[0]?["text"]?.GetValue<string>();
        Assert.NotNull(text);
        using var payload = JsonDocument.Parse(text!);
        Assert.Equal("AutoShutdownPlugin", payload.RootElement[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Invoke_action_forwards_arguments_and_marks_success()
    {
        var catalog = new FakeCatalog();
        var dispatcher = CreateDispatcher(catalog);
        var response = await Rpc(dispatcher, "tools/call", new
        {
            name = "invoke_action",
            arguments = new
            {
                plugin = "AutoShutdownPlugin",
                action = "set_shutdown",
                arguments = new { minutes = 5 },
            },
        });

        var call = Assert.Single(catalog.Calls);
        Assert.Equal("set_shutdown", call.Action);
        Assert.Equal("AutoShutdownPlugin", call.Plugin);
        Assert.Equal("5", call.Arguments!["minutes"]);

        var result = response?["result"];
        Assert.False(result?["isError"]?.GetValue<bool>() ?? true);
        var text = result?["content"]?[0]?["text"]?.GetValue<string>();
        Assert.NotNull(text);
        using var payload = JsonDocument.Parse(text!);
        Assert.Equal("已设置定时关机：5 分钟后", payload.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Unknown_tool_and_invalid_json_return_jsonrpc_errors()
    {
        var dispatcher = CreateDispatcher(new FakeCatalog());
        var unknown = await Rpc(dispatcher, "tools/call", new { name = "no_such_tool", arguments = new { } });
        Assert.Equal(-32602, unknown?["error"]?["code"]?.GetValue<int>());

        var invalid = await dispatcher.HandleAsync(Encoding.UTF8.GetBytes("{not-json"), CancellationToken.None);
        Assert.NotNull(invalid);
        var error = JsonNode.Parse(invalid!)?["error"]?["code"]?.GetValue<int>();
        Assert.Equal(-32700, error);
    }

    [Fact]
    public async Task Hub_tools_expose_quota_and_agent_status_without_arguments()
    {
        var dispatcher = new McpRpcDispatcher(
            HubTools.Create(
                () => Task.FromResult("{\"ok\":true,\"providers\":[]}"),
                () => "{\"ok\":true,\"agents\":[]}"),
            NullPluginLogger.Instance);

        var list = await Rpc(dispatcher, "tools/list", new { });
        var names = list?["result"]?["tools"]?.AsArray()
            .Select(tool => tool?["name"]?.GetValue<string>() ?? "").ToArray() ?? [];
        Assert.Equal(["get_quota", "get_agent_status"], names);

        var quota = await Rpc(dispatcher, "tools/call", new { name = "get_quota", arguments = new { } });
        Assert.False(quota?["result"]?["isError"]?.GetValue<bool>() ?? true);
        Assert.Equal("{\"ok\":true,\"providers\":[]}",
            quota?["result"]?["content"]?[0]?["text"]?.GetValue<string>());

        var status = await Rpc(dispatcher, "tools/call", new { name = "get_agent_status", arguments = new { } });
        Assert.False(status?["result"]?["isError"]?.GetValue<bool>() ?? true);
        Assert.Equal("{\"ok\":true,\"agents\":[]}",
            status?["result"]?["content"]?[0]?["text"]?.GetValue<string>());
    }

    [Fact]
    public async Task Hub_tools_mark_ok_false_payloads_as_tool_errors()
    {
        var dispatcher = new McpRpcDispatcher(
            HubTools.Create(
                () => Task.FromResult("{\"ok\":false,\"error\":\"off\"}"),
                () => "{\"ok\":false,\"error\":\"off\"}"),
            NullPluginLogger.Instance);

        var quota = await Rpc(dispatcher, "tools/call", new { name = "get_quota", arguments = new { } });
        Assert.True(quota?["result"]?["isError"]?.GetValue<bool>());

        var status = await Rpc(dispatcher, "tools/call", new { name = "get_agent_status", arguments = new { } });
        Assert.True(status?["result"]?["isError"]?.GetValue<bool>());
    }
}
