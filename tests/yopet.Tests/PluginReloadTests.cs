using Microsoft.Extensions.DependencyInjection;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Services;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// 插件热重载相关的回归测试：宿主状态快照线程安全、重复刷新保护、刷新时的状态重置。
/// </summary>
public class PluginReloadTests
{
    private sealed class FakeConfig : IConfigService
    {
        public AppConfig Config { get; } = new();
        public void Save() { }
        public string? GetPluginValue(string key) => null;
        public void SetPluginValue(string key, string value) { }
        public void SetPluginValuesBatch(IEnumerable<KeyValuePair<string, string?>> values) { }
    }

    private static (PluginHostImpl Host, PluginLoader Loader) CreateHost()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var loader = new PluginLoader(services, NullPluginScheduler.Instance);
        var host = new PluginHostImpl(
            new FakeConfig(),
            NullPluginScheduler.Instance,
            NullPluginLogger.Instance,
            NullLocalizer.Instance,
            new PluginEventBus(),
            loader);
        return (host, loader);
    }

    private static string CreateTempPluginDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yopet-tests-plugins-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Action_and_config_lists_are_returned_as_snapshots()
    {
        var (host, _) = CreateHost();

        host.RegisterAction(new PluginAction
        {
            Name = "A",
            Target = ActionTarget.ContextMenu,
            Callback = () => Task.CompletedTask,
        });
        host.RegisterAction(new PluginAction
        {
            Name = "F",
            Target = ActionTarget.RadialMenu,
            FileCallback = _ => Task.CompletedTask,
        });
        host.RegisterConfig(new PluginConfigSection { Key = "k", Title = "K" }, "demo");

        var actions = host.PluginActions;
        var files = host.FileActions;
        var configs = host.PluginConfigSections;

        Assert.Single(actions);
        Assert.Single(files);
        Assert.Single(configs);

        // 再注册不会改变之前拿到的快照
        host.RegisterAction(new PluginAction
        {
            Name = "B",
            Target = ActionTarget.ContextMenu,
            Callback = () => Task.CompletedTask,
        });
        Assert.Single(actions);
        Assert.Equal(2, host.PluginActions.Count);
    }

    [Fact]
    public async Task Concurrent_register_and_snapshot_does_not_throw()
    {
        var (host, _) = CreateHost();

        using var cts = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            for (var i = 0; i < 500; i++)
            {
                host.RegisterAction(new PluginAction
                {
                    Name = "A" + i,
                    Target = ActionTarget.ContextMenu,
                    Callback = () => Task.CompletedTask,
                });
                host.RegisterConfig(new PluginConfigSection { Key = "k" + i, Title = "T" + i }, "demo");
            }
        }, TestContext.Current.CancellationToken);

        var reader = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                _ = host.PluginActions.Count;
                _ = host.PluginConfigSections.Count;
            }
        }, TestContext.Current.CancellationToken);

        await writer.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        cts.Cancel();
        await reader.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        Assert.Equal(500, host.PluginActions.Count);
    }

    [Fact]
    public async Task Reload_resets_host_registered_state_and_completes_quickly()
    {
        var (host, loader) = CreateHost();
        var dir = CreateTempPluginDir();
        try
        {
            loader.LoadFromDirectory(dir);

            host.RegisterAction(new PluginAction
            {
                Name = "Old",
                Target = ActionTarget.ContextMenu,
                Callback = () => Task.CompletedTask,
            });
            host.RegisterConfig(new PluginConfigSection { Key = "old", Title = "Old" }, "old");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            await loader.ReloadAllAsync(host);
            sw.Stop();

            Assert.Empty(host.PluginActions);
            Assert.Empty(host.FileActions);
            Assert.Empty(host.PluginConfigSections);
            Assert.Empty(loader.LoadedPlugins);
            Assert.True(sw.ElapsedMilliseconds < 5000, $"空目录热重载耗时 {sw.ElapsedMilliseconds} ms，不应阻塞过久");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Concurrent_reload_requests_are_ignored_while_one_is_running()
    {
        var (host, loader) = CreateHost();
        var dir = CreateTempPluginDir();
        try
        {
            loader.LoadFromDirectory(dir);

            var first = loader.ReloadAllAsync(host);
            var second = loader.ReloadAllAsync(host);

            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

            Assert.Empty(loader.LoadedPlugins);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}

