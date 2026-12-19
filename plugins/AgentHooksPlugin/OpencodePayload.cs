using System.Text.Json;

namespace AgentHooksPlugin;

/// <summary>
/// Opencode hook 载荷解析 —— 权限/问答 JSON 结构 → 强类型模型，
/// 纯静态无宿主依赖，便于单测与跨协议版本演进。
/// </summary>
internal static class OpencodePayload
{
    public sealed record Question(
        string Header,
        string Text,
        IReadOnlyList<Option> Options,
        bool Multiple,
        bool Custom);

    public sealed record Option(string Label, string Description);

    public static List<Question> ParseQuestions(JsonElement root)
    {
        var questions = new List<Question>();

        if (!root.TryGetProperty("questions", out var items) || items.ValueKind != JsonValueKind.Array)
            return questions;

        foreach (var item in items.EnumerateArray())
        {
            var options = new List<Option>();
            if (item.TryGetProperty("options", out var optionItems) && optionItems.ValueKind == JsonValueKind.Array)
            {
                foreach (var option in optionItems.EnumerateArray())
                {
                    options.Add(new Option(
                        GetString(option, "label"),
                        GetString(option, "description")));
                }
            }

            var multiple = item.TryGetProperty("multiple", out var multipleValue)
                && multipleValue.ValueKind == JsonValueKind.True;
            var custom = !item.TryGetProperty("custom", out var customValue)
                || customValue.ValueKind != JsonValueKind.False;

            questions.Add(new Question(
                GetString(item, "header"),
                GetString(item, "question"),
                options,
                multiple,
                custom || options.Count == 0));
        }

        return questions;
    }

    public static string BuildPermissionDetail(JsonElement root)
    {
        var parts = new List<string>();
        var permission = GetString(root, "permission");
        if (!string.IsNullOrWhiteSpace(permission))
            parts.Add(permission);

        var patterns = GetStringArray(root, "patterns");
        if (patterns.Count > 0)
        {
            var patternLines = new List<string>();
            foreach (var pattern in patterns)
                patternLines.Add("• " + pattern);

            parts.Add(string.Join("\n", patternLines));
        }

        var metadataKeys = new[] { "command", "filePath", "path", "url", "description", "title" };
        var metadataLines = new List<string>();
        var metadataShown = false;

        if (root.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in metadataKeys)
            {
                if (!metadata.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
                    continue;

                var text = value.GetString();
                if (string.IsNullOrWhiteSpace(text))
                    continue;

                metadataLines.Add(text);
                metadataShown = true;
            }

            if (!metadataShown)
                metadataLines.Add(metadata.GetRawText());
        }

        if (metadataLines.Count > 0)
            parts.Add(string.Join("\n", metadataLines));

        var detail = string.Join("\n\n", parts);
        return detail.Length > 1200 ? detail[..1200] + "…" : detail;
    }

    public static string GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static List<string> GetStringArray(JsonElement element, string name)
    {
        var values = new List<string>();
        if (!element.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
            return values;

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var value = item.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                    values.Add(value);
            }
        }

        return values;
    }
}
