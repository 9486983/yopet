using System.Text.Json.Nodes;

namespace McpPlugin.Tools;

/// <summary>
/// 「Agent 中心」补充的 MCP 工具 —— 把订阅额度和各本机 Agent 状态直接做成工具，
/// Agent 不必再 list_actions → invoke_action 两步走，一次调用即可拿到。
/// （这两个动作同时也以 <c>[McpAction]</c> 形式挂在插件目录里，走 invoke_action 一样能调。）
/// </summary>
internal static class HubTools
{
    public static IReadOnlyList<IMcpTool> Create(Func<Task<string>> quotaSummary, Func<string> agentStatus) =>
    [
        new GetQuotaTool(quotaSummary),
        new GetAgentStatusTool(agentStatus),
    ];

    private sealed class GetQuotaTool(Func<Task<string>> summary) : IMcpTool
    {
        public string Name => "get_quota";

        // 说明写清楚"不需要参数"，Agent 少走一次 list 工具就能调用
        public string Description =>
            "查询 yopet 订阅额度：一次返回 DeepSeek 余额与 OpenCode Go 订阅用量摘要（JSON）。不需要参数。";

        public JsonObject CreateInputSchema() => new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(),
            ["additionalProperties"] = false,
        };

        public async Task<McpToolResult> CallAsync(JsonObject arguments, CancellationToken cancellationToken)
        {
            var json = await summary();
            var isError = json.StartsWith("{\"ok\":false", StringComparison.Ordinal);
            return new McpToolResult(isError, json);
        }
    }

    private sealed class GetAgentStatusTool(Func<string> status) : IMcpTool
    {
        public string Name => "get_agent_status";

        public string Description =>
            "查询本机各 Agent（reasonix / claude / opencode / alma）状态：是否启用监测、是否在运行、是否正在工作（JSON）。不需要参数。";

        public JsonObject CreateInputSchema() => new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(),
            ["additionalProperties"] = false,
        };

        public Task<McpToolResult> CallAsync(JsonObject arguments, CancellationToken cancellationToken)
        {
            var json = status();
            var isError = json.StartsWith("{\"ok\":false", StringComparison.Ordinal);
            return Task.FromResult(new McpToolResult(isError, json));
        }
    }
}
