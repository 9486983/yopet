using System.Text.Json.Nodes;
using Xunit;
using AgentHubPlugin.Modules;

namespace yopet.Tests;

public class AlmaMcpRegistrationTests
{
    [Fact]
    public void Merge_adds_yopet_entry_and_preserves_other_servers()
    {
        const string existing = """
        {
          "mcpServers": {
            "dbx": { "command": "dbx-mcp.exe" },
            "archery": { "command": "node", "args": ["archery-mcp.mjs"] }
          }
        }
        """;

        var (changed, json) = AlmaMcpRegistration.Merge(existing, 5188);

        Assert.True(changed);
        Assert.NotNull(json);
        var servers = JsonNode.Parse(json!)!["mcpServers"]!.AsObject();
        Assert.Equal("dbx-mcp.exe", servers["dbx"]!["command"]!.GetValue<string>());
        Assert.Equal("node", servers["archery"]!["command"]!.GetValue<string>());
        Assert.Equal("http://127.0.0.1:5188/mcp", servers["yopet"]!["url"]!.GetValue<string>());
        Assert.Equal("streamable-http", servers["yopet"]!["transport"]!.GetValue<string>());
    }

    [Fact]
    public void Merge_creates_config_when_missing()
    {
        var (changed, json) = AlmaMcpRegistration.Merge(null, 6001);

        Assert.True(changed);
        Assert.NotNull(json);
        var yopet = JsonNode.Parse(json!)!["mcpServers"]!["yopet"]!;
        Assert.Equal("http://127.0.0.1:6001/mcp", yopet["url"]!.GetValue<string>());
    }

    [Fact]
    public void Merge_is_noop_when_entry_already_matches()
    {
        var (_, first) = AlmaMcpRegistration.Merge("{\"mcpServers\":{\"yopet\":{}}}", 5188);
        Assert.NotNull(first);

        var (changed, second) = AlmaMcpRegistration.Merge(first, 5188);

        Assert.False(changed);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Merge_updates_port_and_drops_legacy_stdio_fields()
    {
        const string existing = """
        {
          "mcpServers": {
            "yopet": { "command": "old-yopet-mcp", "args": ["--stdio"], "env": { "A": "1" }, "url": "http://127.0.0.1:5188/mcp" }
          }
        }
        """;

        var (changed, json) = AlmaMcpRegistration.Merge(existing, 6002);

        Assert.True(changed);
        var entry = JsonNode.Parse(json!)!["mcpServers"]!["yopet"]!.AsObject();
        Assert.Equal("http://127.0.0.1:6002/mcp", entry["url"]!.GetValue<string>());
        Assert.Equal("streamable-http", entry["transport"]!.GetValue<string>());
        Assert.Null(entry["command"]);
        Assert.Null(entry["args"]);
        Assert.Null(entry["env"]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"mcpServers\":[]}")]
    public void Merge_refuses_to_overwrite_invalid_or_unexpected_config(string existing)
    {
        var (changed, json) = AlmaMcpRegistration.Merge(existing, 5188);

        Assert.False(changed);
        Assert.Null(json);
    }
}
