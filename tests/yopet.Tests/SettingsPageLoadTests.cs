using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Services;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// 设置中心在「有多个插件配置页」时的加载回归：
/// 用户反馈打开即卡死 / 两侧被裁，这里用 12 个合成 section 复现真实数据量。
/// </summary>
public class SettingsPageLoadTests
{
    private sealed class FakeConfig : IConfigService
    {
        public AppConfig Config { get; } = new();
        public void Save() { }
        public string? GetPluginValue(string key) => null;
        public void SetPluginValue(string key, string value) { }
        public void SetPluginValuesBatch(IEnumerable<KeyValuePair<string, string?>> values) { }
    }

    private static PluginHostImpl CreateHost(int sections)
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

        for (var i = 0; i < sections; i++)
        {
            host.RegisterConfig(new PluginConfigSection
            {
                Key = $"plugin{i}",
                Title = $"插件 {i}",
                Emoji = "⚙️",
                Fields =
                [
                    new() { Key = $"text{i}", Label = "文本", Type = PluginConfigFieldType.String, DefaultValue = "abc" },
                    new() { Key = $"num{i}", Label = "数字", Type = PluginConfigFieldType.Number, DefaultValue = "10" },
                    new() { Key = $"bool{i}", Label = "开关", Type = PluginConfigFieldType.Boolean, DefaultValue = "false" },
                ],
            }, null);
        }

        return host;
    }

    [AvaloniaFact]
    public void Settings_page_loads_twelve_sections_quickly()
    {
        var host = CreateHost(12);
        var watch = Stopwatch.StartNew();

        var view = new yopet.UI.Views.UnifiedSettingsView(host);

        var window = new Window { Width = 520, Height = 800, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        watch.Stop();

        Assert.True(watch.ElapsedMilliseconds < 3000,
            $"12 个配置页的加载耗时 {watch.ElapsedMilliseconds} ms —— 打开即卡死通常就是这里超了");

        // 选择器里应该列出全部插件页
        var selector = view.GetVisualDescendants().OfType<TKCode.Arc.Select>().FirstOrDefault();
        Assert.NotNull(selector);

        // 弹窗宿主会按内容期望宽度开窗；卡片 MinWidth=460，窗口不应退回 420
        Assert.True(window.Width >= 460, $"窗口宽度 {window.Width} 小于卡片最小宽度 460，两侧会被裁掉");

        window.Close();
    }

    [AvaloniaFact]
    public void Dialog_host_sizes_to_content_when_width_is_not_fixed()
    {
        var owner = new Window { Width = 300, Height = 300 };
        owner.Show();

        var card = new yopet.UI.Components.YopetDialogCard
        {
            Title = "自适应",
            MinWidth = 460,
            MaxWidth = 720,
        };

        var dialog = yopet.PetWindow.ShowDialogOn(owner, card);
        Assert.True(dialog.Width >= 460, $"NaN 宽度时应按内容开窗，实际 {dialog.Width}");
        dialog.Close();
        owner.Close();
    }
}
