using System.Text.Json;
using System.Text.Json.Nodes;
using yopet.Sdk;

namespace McpPlugin.Tools;

/// <summary>面向 <see cref="IPluginCatalog"/> 的 MCP 工具集合：列出插件、列出 Action、调用 Action。</summary>
internal static class PluginCatalogTools
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static IReadOnlyList<IMcpTool> CreateDefault(IPluginCatalog catalog) =>
    [
        new ListPluginsTool(catalog),
        new ListActionsTool(catalog),
        new InvokeActionTool(catalog),
    ];

    private sealed class ListPluginsTool(IPluginCatalog catalog) : IMcpTool
    {
        public string Name => "list_plugins";

        public string Description =>
            "列出 yopet 当前全部插件（含 ID、名称、版本、健康状态与动作数量）。后续调用动作时 plugin 可传这里的 id 或 name。";

        public JsonObject CreateInputSchema() => new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(),
            ["additionalProperties"] = false,
        };

        public Task<McpToolResult> CallAsync(JsonObject arguments, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(catalog.GetPlugins(), JsonOptions);
            return Task.FromResult(new McpToolResult(false, json));
        }
    }

    private sealed class ListActionsTool(IPluginCatalog catalog) : IMcpTool
    {
        public string Name => "list_actions";

        public string Description =>
            "列出插件 Action（包含菜单动作、文件动作与可编程 Api 动作）。可选 plugin 传入插件 ID 或显示名称过滤；不传返回全部插件的所有 Action。结果中的 id/parameters 可用于 invoke_action。";

        public JsonObject CreateInputSchema()
        {
            var properties = new JsonObject
            {
                ["plugin"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "可选，插件 ID 或显示名称（如 AutoShutdownPlugin / 定时关机）",
                },
            };
            return new JsonObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["additionalProperties"] = false,
            };
        }

        public Task<McpToolResult> CallAsync(JsonObject arguments, CancellationToken cancellationToken)
        {
            var plugin = JsonToolHelpers.GetString(arguments["plugin"]);
            if (string.IsNullOrWhiteSpace(plugin)) plugin = null;

            var json = JsonSerializer.Serialize(catalog.GetActions(plugin), JsonOptions);
            return Task.FromResult(new McpToolResult(false, json));
        }
    }

    private sealed class InvokeActionTool(IPluginCatalog catalog) : IMcpTool
    {
        public string Name => "invoke_action";

        public string Description =>
            "调用任意已注册插件的 Action。先调用 list_actions 查看动作 id 与 parameters。示例：定时关机插件 plugin=\"AutoShutdownPlugin\"，action=\"set_shutdown\"，arguments={\"minutes\":5}。";

        public JsonObject CreateInputSchema()
        {
            var required = new JsonArray();
            required.Add("action");

            var properties = new JsonObject
            {
                ["plugin"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "可选，插件 ID 或显示名称；动作名全局唯一时可省略",
                },
                ["action"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "动作 ID（如 set_shutdown）或动作名称（如 定时关机）",
                },
                ["arguments"] = new JsonObject
                {
                    ["type"] = "object",
                    ["description"] = "动作参数键值对象，例如 {\"minutes\": 5}；数字/布尔会转为字符串传递",
                    ["additionalProperties"] = true,
                },
            };

            return new JsonObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["required"] = required,
                ["additionalProperties"] = false,
            };
        }

        public async Task<McpToolResult> CallAsync(JsonObject arguments, CancellationToken cancellationToken)
        {
            var plugin = JsonToolHelpers.GetString(arguments["plugin"]);
            var action = JsonToolHelpers.GetString(arguments["action"]);
            if (string.IsNullOrWhiteSpace(action))
                return new McpToolResult(true, "缺少必填参数 action（请先调用 list_actions 查看可用动作）");

            IReadOnlyDictionary<string, string?>? actionArguments = null;
            if (arguments["arguments"] is JsonObject rawArguments)
            {
                var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, value) in rawArguments)
                    values[key] = JsonToolHelpers.ToArgumentText(value);
                actionArguments = values;
            }

            var result = await catalog.InvokeActionAsync(
                action.Trim(),
                string.IsNullOrWhiteSpace(plugin) ? null : plugin.Trim(),
                actionArguments,
                cancellationToken);

            var payload = new JsonObject
            {
                ["ok"] = result.Ok,
                ["plugin"] = plugin ?? "",
                ["action"] = action,
                ["message"] = result.Message,
            };
            return new McpToolResult(!result.Ok, payload.ToJsonString());
        }
    }
}
