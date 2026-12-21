using System.Text.Json.Nodes;

namespace McpPlugin.Tools;

internal sealed record McpToolResult(bool IsError, string Text);

/// <summary>MCP 工具扩展点 —— 新增工具只需实现本接口并加入工具集合。</summary>
internal interface IMcpTool
{
    string Name { get; }
    string Description { get; }
    JsonObject CreateInputSchema();
    Task<McpToolResult> CallAsync(JsonObject arguments, CancellationToken cancellationToken);
}

internal static class JsonToolHelpers
{
    public static string? GetString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static string? ToArgumentText(JsonNode? node)
    {
        if (node is null) return null;

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text)) return text;
            return value.ToJsonString();
        }

        if (node is JsonArray array)
        {
            var items = array
                .Select(ToArgumentText)
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .ToArray();
            return string.Join("\n", items);
        }

        return node.ToJsonString();
    }
}
