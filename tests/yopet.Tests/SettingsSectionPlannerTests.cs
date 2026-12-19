using Xunit;
using yopet.Sdk;
using yopet.UI.Views;

namespace yopet.Tests;

public class SettingsSectionPlannerTests
{
    private static PluginConfigSection Section(string key, string title, string? pluginName = null,
        bool hide = false) => new()
    {
        Key = key,
        Title = title,
        PluginName = pluginName,
        HideFromSettings = hide,
    };

    [Fact]
    public void Order_filters_hidden_and_puts_setting_first()
    {
        var ordered = SettingsSectionPlanner.Order(new[]
        {
            Section("todo", "待办", "TodoPlugin"),
            Section("hidden", "隐藏", "HiddenPlugin", hide: true),
            Section("setting", "设置", "SettingPlugin"),
            Section("automation", "自动化", "AutomationPlugin"),
        });

        Assert.Equal(new[] { "setting", "automation", "todo" }, ordered.Select(s => s.Key).ToArray());
    }

    [Fact]
    public void ResolveSelection_prefers_previous_key_then_setting_then_first()
    {
        var ordered = SettingsSectionPlanner.Order(new[]
        {
            Section("todo", "待办", "TodoPlugin"),
            Section("setting", "设置", "SettingPlugin"),
            Section("automation", "自动化", "AutomationPlugin"),
        });

        // 排序后 setting 在第 0 位，automation 第 1，todo 第 2
        Assert.Equal(0, SettingsSectionPlanner.ResolveSelection(ordered, null));
        Assert.Equal(2, SettingsSectionPlanner.ResolveSelection(ordered, "TODO"));
        Assert.Equal(0, SettingsSectionPlanner.ResolveSelection(ordered, "missing"));
        Assert.Equal(-1, SettingsSectionPlanner.ResolveSelection(Array.Empty<PluginConfigSection>(), "todo"));
    }

    [Fact]
    public void Cron_presets_are_stable_five_entries()
    {
        var presets = SettingsSectionPlanner.DefaultCronPresets();
        Assert.Equal(5, presets.Count);
        Assert.All(presets, preset => Assert.False(string.IsNullOrWhiteSpace(preset.Label)));
        Assert.All(presets, preset => Assert.False(string.IsNullOrWhiteSpace(preset.Value)));
    }
}
