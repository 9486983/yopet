using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Services;
using yopet.UI.Components;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// 设置中心的外壳来自 XAML（`UnifiedSettingsView.axaml`），这里验证它真的被加载并能挂上内容。
/// </summary>
public class SettingsPageXamlTests
{
    private sealed class FakeConfig : IConfigService
    {
        public AppConfig Config { get; } = new();
        public void Save() { }
        public string? GetPluginValue(string key) => null;
        public void SetPluginValue(string key, string value) { }
        public void SetPluginValuesBatch(IEnumerable<KeyValuePair<string, string?>> values) { }
    }

    private static IPluginHost CreateHost()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var loader = new PluginLoader(services, NullPluginScheduler.Instance);
        return new PluginHostImpl(
            new FakeConfig(),
            NullPluginScheduler.Instance,
            NullPluginLogger.Instance,
            NullLocalizer.Instance,
            new PluginEventBus(),
            loader);
    }

    [AvaloniaFact]
    public void Settings_view_loads_shell_and_content_host()
    {
        var view = new yopet.UI.Views.UnifiedSettingsView(CreateHost());

        var window = new Window { Width = 520, Height = 780, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var card = view.GetVisualDescendants().OfType<YopetDialogCard>().FirstOrDefault();
        Assert.NotNull(card);
        Assert.False(string.IsNullOrWhiteSpace(card!.Title));

        // 内容区与操作区都挂上了（否则页面会是空的）
        Assert.NotNull(view.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault());
        Assert.NotEmpty(view.GetVisualDescendants().OfType<TKCode.Arc.Button>());

        window.Close();
    }

    [AvaloniaFact]
    public void Settings_page_renders_fields_from_a_config_section()
    {
        var view = new yopet.UI.Views.UnifiedSettingsView(CreateHost());

        // 直接走渲染管线（真实入口是插件提供 section，测试里没有插件，因此用反射喂一份）
        var section = new PluginConfigSection
        {
            Key = "setting",
            Title = "设置",
            Emoji = "⚙️",
            Fields =
            [
                new() { Key = "st_anim_speed", Label = "动画速度", Type = PluginConfigFieldType.Number, DefaultValue = "120" },
                new() { Key = "st_dark_theme", Label = "深色模式", Type = PluginConfigFieldType.Boolean, DefaultValue = "false" },
                new() { Key = "st_language", Label = "语言", Type = PluginConfigFieldType.Dropdown, DefaultValue = "zh-CN",
                        Options = [new() { Label = "简体中文", Value = "zh-CN" }, new() { Label = "English", Value = "en-US" }] },
            ],
        };

        var render = typeof(yopet.UI.Views.UnifiedSettingsView)
            .GetMethod("RenderSection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        render.Invoke(view, [section, false]);

        var window = new Window { Width = 520, Height = 780, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("动画速度", texts);
        Assert.Contains("深色模式", texts);

        Assert.NotEmpty(view.GetVisualDescendants().OfType<TKCode.Arc.NumberField>());
        Assert.NotEmpty(view.GetVisualDescendants().OfType<TKCode.Arc.Switch>());
        Assert.NotEmpty(view.GetVisualDescendants().OfType<TKCode.Arc.Select>());

        window.Close();
    }

    [AvaloniaFact]
    public void Settings_section_renders_header_and_fields_from_view_model()
    {
        var group = new yopet.Views.SettingsGroupViewModel("常规", "影响整只宠物的行为", TKCode.Arc.Icons.Lucide.LucideIconKind.Settings);
        group.Fields.Add(new yopet.Views.SettingsFieldViewModel(
            "st_anim_speed",
            new TKCode.Arc.Input { Label = "动画速度", Text = "120" }));

        var view = new yopet.Views.SettingsSectionView { DataContext = group };
        var window = new Window { Width = 460, Height = 420, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("常规", texts);
        Assert.Contains("影响整只宠物的行为", texts);

        // 字段编辑器真的进了可视树
        var input = view.GetVisualDescendants().OfType<TKCode.Arc.Input>().FirstOrDefault();
        Assert.NotNull(input);
        Assert.Equal("120", input!.Text);

        window.Close();
    }
}
