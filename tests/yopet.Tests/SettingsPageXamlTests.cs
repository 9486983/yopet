using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.LogicalTree;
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

        // 页面本身不再带卡片（外壳由宿主统一提供），这里校验页面内容宿主都就位
        Assert.NotNull(view.Content);
        Assert.IsAssignableFrom<yopet.UI.Components.IDialogPage>(view);
        Assert.NotNull(((yopet.UI.Components.IDialogPage)view).Actions);

        // 内容区在页面上；保存按钮通过 IDialogPage 交给宿主外壳（不再自己搭操作条）
        Assert.NotNull(view.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault());
        Assert.IsType<TKCode.Arc.Button>(((yopet.UI.Components.IDialogPage)view).Actions);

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
        var window = new Window { Width = 520, Height = 780, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        // 页面在有插件时会走 ReloadSections→RenderSection；测试里没有插件，
        // 因此直接调用 RenderSection，断言它产出的 ViewModel（类型映射 + 分组）。
        render.Invoke(view, [section, false]);

        var groupsField = typeof(yopet.UI.Views.UnifiedSettingsView)
            .GetField("_groups", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var groups = ((System.Collections.IEnumerable)groupsField.GetValue(view)!)
            .Cast<yopet.Views.SettingsGroupViewModel>()
            .ToList();

        Assert.Single(groups);
        // 3 个字段 + 主题选择器（跟在 st_anim_speed 后面，位置和改动前一致）
        Assert.Equal(4, groups[0].Fields.Count);
        Assert.IsType<yopet.Views.NumberSettingsField>(groups[0].Fields[0]);
        Assert.IsType<yopet.Views.CustomSettingsField>(groups[0].Fields[1]);
        Assert.IsType<yopet.Views.BoolSettingsField>(groups[0].Fields[2]);
        Assert.IsType<yopet.Views.DropdownSettingsField>(groups[0].Fields[3]);

        // 值真的从配置里带出来了
        Assert.Equal(120m, ((yopet.Views.NumberSettingsField)groups[0].Fields[0]).Value);
        Assert.Equal("zh-CN", ((yopet.Views.DropdownSettingsField)groups[0].Fields[3]).SelectedValue);

        window.Close();
    }

    [AvaloniaFact]
    public void Editing_a_field_writes_back_into_the_view_model()
    {
        // 保存时读的是 ViewModel.Read()，所以「控件 → VM」这条双向绑定必须在，
        // 否则用户改了值、点保存却写回旧值 —— 这种问题肉眼看不出来。
        var field = new yopet.Views.TextSettingsField("k") { Label = "名称", Text = "旧值" };
        var group = new yopet.Views.SettingsGroupViewModel("常规", null, TKCode.Arc.Icons.Lucide.LucideIconKind.Settings);
        group.Fields.Add(field);

        var view = new yopet.Views.SettingsSectionView { DataContext = group };
        var window = new Window { Width = 460, Height = 320, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var input = view.GetVisualDescendants().OfType<TKCode.Arc.Input>().First();
        Assert.Equal("旧值", input.Text);

        input.Text = "新值";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("新值", field.Text);
        Assert.Equal("新值", field.Read());

        window.Close();
    }

    [AvaloniaFact]
    public void Settings_section_renders_header_and_fields_from_view_model()
    {
        var group = new yopet.Views.SettingsGroupViewModel("常规", "影响整只宠物的行为", TKCode.Arc.Icons.Lucide.LucideIconKind.Settings);
        group.Fields.Add(new yopet.Views.NumberSettingsField("st_anim_speed")
        {
            Label = "动画速度",
            Value = 120,
        });

        var view = new yopet.Views.SettingsSectionView { DataContext = group };
        var window = new Window { Width = 460, Height = 420, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("常规", texts);
        Assert.Contains("影响整只宠物的行为", texts);

        // 字段编辑器真的进了可视树
        var number = view.GetVisualDescendants().OfType<TKCode.Arc.NumberField>().FirstOrDefault();
        Assert.NotNull(number);
        Assert.Equal(120m, number!.Value);

        window.Close();
    }
}
