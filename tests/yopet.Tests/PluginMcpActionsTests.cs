using System.Reflection;
using Xunit;
using yopet.Sdk;

namespace yopet.Tests;

/// <summary>
/// Automation / Todo / Setting 三个插件通过 [McpAction] 暴露给 Agent / MCP 的动作回归：
/// 关键动作齐全，且每个动作都有给 Agent 看的名称与说明。
/// </summary>
public class PluginMcpActionsTests
{
    private static IReadOnlyList<McpActionAttribute> ActionsOf(Type pluginType) =>
        pluginType
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Select(method => method.GetCustomAttribute<McpActionAttribute>(inherit: true))
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!)
            .ToList();

    private static void AssertActions(Type pluginType, params string[] expectedKeys)
    {
        var actions = ActionsOf(pluginType);
        var keys = actions.Select(action => action.Key).Where(key => key is not null).ToArray();

        foreach (var expected in expectedKeys)
            Assert.Contains(expected, keys);

        Assert.All(actions, action =>
        {
            Assert.False(string.IsNullOrWhiteSpace(action.Key));
            Assert.False(string.IsNullOrWhiteSpace(action.Name));
            Assert.False(string.IsNullOrWhiteSpace(action.Description));
        });
    }

    [Fact]
    public void Setting_plugin_exposes_settings_mcp_actions()
    {
        AssertActions(typeof(global::SettingPlugin.SettingPlugin),
            "get_settings",
            "set_setting");
    }

    [Fact]
    public void Automation_plugin_exposes_program_and_script_mcp_actions()
    {
        AssertActions(typeof(global::Automation.AutomationPlugin),
            "list_program_rules",
            "list_scripts",
            "run_program_rule",
            "stop_program_rule",
            "run_script");
    }

    [Fact]
    public void Todo_plugin_exposes_todo_mcp_actions()
    {
        AssertActions(typeof(global::TodoPlugin.TodoBoardPlugin),
            "list_todos",
            "add_todo",
            "update_todo",
            "delete_todo");
    }
}
