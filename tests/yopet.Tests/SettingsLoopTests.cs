using System.Collections.Concurrent;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Services;
using TKCode.Arc;
using yopet.Views;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// 「打开设置中心就卡死」的回归：下拉/开关在绑定初始化时会回调，
/// 而回调里 SetLanguage 又会触发整页重建 —— 实测一秒内重建 1789 次，UI 线程被锁死。
/// </summary>
public class SettingsLoopTests
{
    private sealed class FakeConfig : IConfigService
    {
        public AppConfig Config { get; } = new();
        public void Save() { }
        public string? GetPluginValue(string key) => null;
        public void SetPluginValue(string key, string value) { }
        public void SetPluginValuesBatch(IEnumerable<KeyValuePair<string, string?>> values) { }
    }

    private sealed class CountingLogger : IPluginLogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public string LogPath { get; set; } = "";
        public IPluginLogger For(string source) => this;
        public void Debug(string message) => Messages.Enqueue("DEBUG " + message);
        public void Info(string message) => Messages.Enqueue("INFO " + message);
        public void Warn(string message) => Messages.Enqueue("WARN " + message);
        public void Error(string message, Exception? ex = null) => Messages.Enqueue("ERROR " + message);
    }

    [Fact]
    public void Dropdown_does_not_fire_when_binding_writes_back_the_initial_value()
    {
        var fired = new List<string>();
        var field = new DropdownSettingsField("st_language")
        {
            Options = [new SelectOption("zh-CN", "简体中文"), new SelectOption("en-US", "English")],
            InitialValue = "en-US",
            Selected = value => fired.Add(value),
        };

        // 控件绑定时会先写 null，再写回初始值
        field.SelectedValue = null;
        field.SelectedValue = "en-US";

        Assert.Empty(fired);

        // 用户真的改了才回调
        field.SelectedValue = "zh-CN";
        Assert.Equal(["zh-CN"], fired);
    }

    [Fact]
    public void Bool_does_not_fire_when_binding_writes_back_the_initial_value()
    {
        var fired = new List<bool>();
        var field = new BoolSettingsField("st_dark_theme")
        {
            InitialChecked = true,
            Toggled = value => fired.Add(value),
        };

        // 绑定写回同一个值：不回调
        field.IsChecked = true;
        Assert.Empty(fired);

        // 用户真的改了：回调一次
        field.IsChecked = false;
        Assert.Equal([false], fired);
    }

    [AvaloniaFact]
    public void Settings_page_with_language_field_renders_once()
    {
        var logger = new CountingLogger();
        var services = new ServiceCollection().BuildServiceProvider();
        var loader = new PluginLoader(services, NullPluginScheduler.Instance);
        var host = new PluginHostImpl(
            new FakeConfig(), NullPluginScheduler.Instance, logger,
            NullLocalizer.Instance, new PluginEventBus(), loader);

        host.RegisterConfig(new PluginConfigSection
        {
            Key = "setting",
            Title = "设置",
            Emoji = "⚙️",
            Fields =
            [
                new() { Key = "st_language", Label = "语言", Type = PluginConfigFieldType.Dropdown, DefaultValue = "en-US",
                        Options = [new() { Label = "简体中文", Value = "zh-CN" }, new() { Label = "English", Value = "en-US" }] },
                new() { Key = "st_dark_theme", Label = "深色模式", Type = PluginConfigFieldType.Boolean, DefaultValue = "false" },
                new() { Key = "st_anim_speed", Label = "动画速度", Type = PluginConfigFieldType.Number, DefaultValue = "120" },
            ],
        }, null);

        var page = new yopet.UI.Views.UnifiedSettingsView(host);
        var window = new Window { Width = 520, Height = 780, Content = page };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var renders = logger.Messages.Count(m => m.Contains("渲染 setting"));
        var storms = logger.Messages.Count(m => m.Contains("渲染风暴"));

        window.Close();

        Assert.True(renders <= 3, $"同一秒渲染了 {renders} 次 —— 说明又在循环重建");
        Assert.Equal(0, storms);
    }
}
