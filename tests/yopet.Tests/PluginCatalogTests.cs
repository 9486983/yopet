using Xunit;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Services;

namespace yopet.Tests;

/// <summary>统一插件目录与 Action 调用（MCP 网关依赖的宿主能力）回归测试。</summary>
public class PluginCatalogTests
{
    private sealed class FakeConfig : IConfigService
    {
        public AppConfig Config { get; } = new();
        public void Save() { }
        public string? GetPluginValue(string key) => null;
        public void SetPluginValue(string key, string value) { }
        public void SetPluginValuesBatch(IEnumerable<KeyValuePair<string, string?>> values) { }
    }

    private static PluginHostImpl CreateHost() =>
        new(new FakeConfig(), NullPluginScheduler.Instance, NullPluginLogger.Instance,
            NullLocalizer.Instance, new PluginEventBus(), null!);

    [Fact]
    public async Task Api_action_is_catalogued_invoked_with_arguments_and_hidden_from_menus()
    {
        var host = CreateHost();
        string? receivedMinutes = null;

        host.RegisterAction(new PluginAction
        {
            Key = "set_shutdown",
            Name = "设置定时关机",
            Description = "设置定时关机",
            Target = ActionTarget.Api,
            Parameters = [new PluginActionParameter("minutes", "integer", "分钟数", Required: true)],
            InvokeCallback = arguments =>
            {
                receivedMinutes = arguments.GetValueOrDefault("minutes");
                return Task.FromResult<string?>("done");
            },
        });

        Assert.Empty(host.PluginActions);
        Assert.Empty(host.FileActions);

        var action = Assert.Single(host.GetActions(), item => item.Id == "set_shutdown");
        Assert.Equal("api", action.Target);
        Assert.True(action.AcceptsArguments);
        Assert.Equal("minutes", Assert.Single(action.Parameters).Name);

        var result = await host.InvokeActionAsync(
            "set_shutdown",
            arguments: new Dictionary<string, string?> { ["minutes"] = "5" },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
        Assert.Equal("done", result.Message);
        Assert.Equal("5", receivedMinutes);
    }

    [Fact]
    public async Task Invoke_action_reports_missing_action_and_callback_failures()
    {
        var host = CreateHost();
        host.RegisterAction(new PluginAction
        {
            Key = "explode",
            Name = "会失败的动作",
            Target = ActionTarget.Api,
            InvokeCallback = _ => throw new InvalidOperationException("boom"),
        });

        var missing = await host.InvokeActionAsync("does_not_exist", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(missing.Ok);
        Assert.Contains("does_not_exist", missing.Message);

        var failed = await host.InvokeActionAsync("explode", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(failed.Ok);
        Assert.Equal("boom", failed.Message);
    }

    [Fact]
    public async Task Radial_action_receives_parsed_files_argument()
    {
        var host = CreateHost();
        string[]? receivedFiles = null;
        host.RegisterAction(new PluginAction
        {
            Name = "Convert",
            Target = ActionTarget.RadialMenu,
            FileCallback = files =>
            {
                receivedFiles = files;
                return Task.CompletedTask;
            },
        });

        var descriptor = Assert.Single(host.GetActions(), item => item.Name == "Convert");
        Assert.Equal("radial_menu", descriptor.Target);
        Assert.Contains(descriptor.Parameters, parameter => parameter.Name == "files");

        var result = await host.InvokeActionAsync(
            "Convert",
            arguments: new Dictionary<string, string?> { ["files"] = "a.txt\nb.txt" },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
        Assert.Equal(new[] { "a.txt", "b.txt" }, receivedFiles);
    }

    [Fact]
    public async Task Unknown_plugin_filter_returns_empty_actions()
    {
        var host = CreateHost();
        host.RegisterAction(new PluginAction
        {
            Key = "ping",
            Target = ActionTarget.Api,
            InvokeCallback = _ => Task.FromResult<string?>("pong"),
        });

        Assert.Empty(host.GetActions("no-such-plugin"));
        var result = await host.InvokeActionAsync(
            "ping",
            plugin: "no-such-plugin",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Ok);
    }
}
