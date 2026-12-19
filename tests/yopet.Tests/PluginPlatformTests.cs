using System.Reflection;
using Xunit;
using yopet.Sdk;

namespace yopet.Tests;

public class PluginPlatformTests
{
    [Theory]
    [InlineData(PluginPlatforms.Windows, PluginPlatforms.Windows, true)]
    [InlineData(PluginPlatforms.Windows, PluginPlatforms.Linux, false)]
    [InlineData(PluginPlatforms.Windows | PluginPlatforms.Linux, PluginPlatforms.Linux, true)]
    [InlineData(PluginPlatforms.Windows | PluginPlatforms.Linux, PluginPlatforms.MacOS, false)]
    [InlineData(PluginPlatforms.All, PluginPlatforms.MacOS, true)]
    [InlineData(PluginPlatforms.None, PluginPlatforms.Windows, false)]
    public void Supports_matches_flags(PluginPlatforms declared, PluginPlatforms current, bool expected)
    {
        Assert.Equal(expected, declared.Supports(current));
    }

    [Fact]
    public void Current_platform_is_detected_on_host()
    {
        Assert.NotEqual(PluginPlatforms.None, PluginPlatformsExtensions.Current);
        Assert.True(PluginPlatforms.All.SupportsCurrent());
    }

    [Fact]
    public void Display_string_is_readable_for_all_and_specific()
    {
        Assert.Equal("Windows / macOS / Linux", PluginPlatforms.All.ToDisplayString());
        Assert.Contains("Windows", PluginPlatforms.Windows.ToDisplayString());
        Assert.Equal("无", PluginPlatforms.None.ToDisplayString());
    }

    [Fact]
    public void Plugin_attribute_defaults_to_all_platforms()
    {
        var attribute = new PluginAttribute("test");
        Assert.Equal(PluginPlatforms.All, attribute.SupportedPlatforms);
    }

    [Fact]
    public void Bundled_todo_plugin_declares_supported_platforms()
    {
        var type = typeof(TodoPlugin.TodoBoardPlugin);
        var attribute = type.GetCustomAttribute<PluginAttribute>();
        Assert.NotNull(attribute);
        Assert.NotEqual(PluginPlatforms.None, attribute!.SupportedPlatforms);
    }
}
