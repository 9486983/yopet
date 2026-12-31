using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.LogicalTree;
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
                // 第一个用真实设置页的 key，让主题选择器参与渲染（它是跨 section 复用的同一实例）
                Key = i == 0 ? "setting" : $"plugin{i}",
                Title = $"插件 {i}",
                Emoji = "⚙️",
                Fields =
                [
                    new() { Key = i == 0 ? "st_anim_speed" : $"text{i}", Label = "动画速度", Type = PluginConfigFieldType.Number, DefaultValue = "120" },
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
    public void Switching_all_sections_does_not_throw_or_stall()
    {
        var host = CreateHost(12);
        var page = new yopet.UI.Views.UnifiedSettingsView(host);

        var owner = new Window { Width = 400, Height = 400 };
        owner.Show();

        var dialog = yopet.PetWindow.ShowDialogOn(owner, yopet.UI.Components.DialogPageHost.Prepare(page, "设置中心"));
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        dialog.UpdateLayout();

        var selector = (TKCode.Arc.Select)typeof(yopet.UI.Views.UnifiedSettingsView)
            .GetField("_selector", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(page)!;

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 12; i++)
        {
            selector.SelectedIndex = i % 12;
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
        }
        // 切回设置页：主题选择器是同一个实例，反复复用不能出现「已经挂在别处」
        selector.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        dialog.UpdateLayout();
        watch.Stop();

        var pickers = page.GetLogicalDescendants().OfType<yopet.UI.Components.ThemePicker>().ToList();

        dialog.Close();
        owner.Close();

        Assert.Single(pickers);
        Assert.True(watch.ElapsedMilliseconds < 5000, $"切换 12 个 section 用了 {watch.ElapsedMilliseconds} ms");
    }

    [AvaloniaFact]
    public void Page_uses_the_shared_dialog_shell()
    {
        var host = CreateHost(1);
        var page = new yopet.UI.Views.UnifiedSettingsView(host);

        var prepared = yopet.UI.Components.DialogPageHost.Prepare(page, "设置中心");
        var card = Assert.IsType<yopet.UI.Components.YopetDialogCard>(prepared);

        // 外壳和其它插件页是同一个类型（圆角/内边距/标题行都由它统一提供）
        Assert.Same(page, card.Body);
        Assert.True(card.Compact);
        Assert.NotNull(card.Actions);   // 保存按钮来自页面，通过 IDialogPage 交回外壳
        Assert.Equal(TKCode.Arc.Icons.Lucide.LucideIconKind.Settings, card.Icon);

        // 宽度必须来自页面声明，不能靠「未挂载时测量」——那样会量成 100 多像素，窗口被压窄、内容两侧被裁
        Assert.Equal(yopet.UI.Theme.YopetLayout.DialogWidth, card.Width);
    }

    [AvaloniaFact]
    public void Settings_page_has_no_horizontal_overflow_at_global_width()
    {
        var host = CreateHost(1);
        var page = new yopet.UI.Views.UnifiedSettingsView(host);
        var card = (yopet.UI.Components.YopetDialogCard)
            yopet.UI.Components.DialogPageHost.Prepare(page, "设置中心");

        var window = new Window { Width = yopet.UI.Theme.YopetLayout.DialogWidth, Height = 800, Content = card };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        // 主题色卡有自己的横向滚动（故意可滚），不算页面溢出
        var pickers = page.GetVisualDescendants().OfType<yopet.UI.Components.ThemePicker>().ToList();
        var overflows = page.GetVisualDescendants().OfType<ScrollViewer>()
            .Where(sv => !pickers.Any(p => p.IsVisualAncestorOf(sv) || ReferenceEquals(p, sv.Parent)))
            .Where(sv => sv.Extent.Width > sv.Viewport.Width + 0.5)
            .Select(sv => $"{sv.Extent.Width:0.#} > {sv.Viewport.Width:0.#}")
            .ToList();
        // 色卡必须保持一排（放不下就横向滚动，不许换行）
        var picker = pickers.FirstOrDefault();
        var pickerOverflow = picker is not null && picker.DesiredSize.Width > page.Bounds.Width + 0.5
            ? $"{picker.DesiredSize.Width:0.#} > {page.Bounds.Width:0.#}"
            : null;
        var grid = picker?.GetVisualDescendants().OfType<UniformGrid>().FirstOrDefault();
        var pickerColumns = grid?.Columns ?? 0;

        window.Close();

        // 全局宽度下不允许出现横向滚动 / 内容超宽（色卡会自动换成两行）
        Assert.Empty(overflows);
        Assert.Null(pickerOverflow);
        if (picker is not null) Assert.True(pickerColumns >= 6, $"色卡列数={pickerColumns}，应保持一排");
    }

    [AvaloniaFact]
    public void Settings_dialog_has_a_stable_height()
    {
        var host = CreateHost(1);
        var page = new yopet.UI.Views.UnifiedSettingsView(host);
        var card = (yopet.UI.Components.YopetDialogCard)
            yopet.UI.Components.DialogPageHost.Prepare(page, "设置中心");

        var window = new Window { Width = card.Width, Height = card.Height, Content = card };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var scroll = page.GetVisualDescendants().OfType<ScrollViewer>()
            .FirstOrDefault(sv => sv.Extent.Height > 0);
        var selects = page.GetVisualDescendants().OfType<TKCode.Arc.Select>().ToList();

        window.Close();

        // 高度固定：内容多少都不变，太矮时下拉框展开会超出窗口
        Assert.Equal(yopet.UI.Theme.YopetLayout.DialogHeight, card.Height, 3);
        Assert.Equal(yopet.UI.Theme.YopetLayout.DialogHeight, window.Bounds.Height, 0);

        // 内容超出时在内部滚动，而不是把窗口撑高/裁掉
        Assert.NotNull(scroll);
        Assert.True(scroll!.Extent.Height >= scroll.Viewport.Height);

        // 下拉展开高度封顶，长列表内部滚动
        Assert.All(selects, sel => Assert.Equal(yopet.UI.Theme.YopetLayout.DropDownMaxHeight, sel.MaxDropDownHeight, 3));
    }

    [AvaloniaFact]
    public void Dialog_fields_use_compact_density()
    {
        var host = CreateHost(1);
        var page = new yopet.UI.Views.UnifiedSettingsView(host);
        var card = (yopet.UI.Components.YopetDialogCard)
            yopet.UI.Components.DialogPageHost.Prepare(page, "设置中心");

        var window = new Window { Width = card.Width, Height = card.Height, Content = card };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        // 下拉框走 Arc 自带的 Small；文本框/数字框统一到 FieldHeight
        var selects = page.GetVisualDescendants().OfType<TKCode.Arc.Select>().ToList();
        var inputs = page.GetVisualDescendants().OfType<TKCode.Arc.Input>().ToList();
        var selectHeight = selects.FirstOrDefault()?.Bounds.Height ?? 0;
        var inputHeight = inputs.FirstOrDefault()?.Bounds.Height ?? 0;
        // 尺寸来自全局样式：要在控件还挂在窗口里时读（窗口关闭后样式值会回落到默认档）
        var selectState = string.Join(" | ", selects.Select(sel => $"size={sel.Size},h={sel.Bounds.Height:0.#},parent={sel.Parent?.GetType().Name}"));
        var allSelectsSmall = selects.All(sel => sel.Size == TKCode.Arc.ControlSize.Small);

        window.Close();

        Assert.True(allSelectsSmall, selectState);
        // 60 = 标签行 + 34 的触发器（Arc 默认是 68）；这里只守住「确实变矮了」
        Assert.True(selectHeight is > 0 and < 66, $"下拉框高度 {selectHeight:0.#} 仍然偏大");
        if (inputs.Count > 0)
            Assert.True(inputHeight <= yopet.UI.Theme.YopetLayout.FieldHeight + 1,
                $"文本框高度 {inputHeight:0.#} 没被压到 {yopet.UI.Theme.YopetLayout.FieldHeight}");
    }

    [AvaloniaFact]
    public void Settings_page_fits_inside_the_card_without_clipping()
    {
        var host = CreateHost(1);
        var page = new yopet.UI.Views.UnifiedSettingsView(host);
        var card = (yopet.UI.Components.YopetDialogCard)
            yopet.UI.Components.DialogPageHost.Prepare(page, "设置中心");

        var window = new Window { Width = card.Width, Height = 800, Content = card };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        // 卡片 16 的内边距 + 页面 480 写死宽度 = 内容比可用宽度宽 32，两侧各被裁 16（真实事故）
        // 页面根不要写死宽度：卡片有 16 的内边距，写死就会比可用宽度宽、内容两侧各被裁
        var root = (Control)page.Content!;

        Assert.True(double.IsNaN(root.Width), $"页面根不要写死宽度（现在 Width={root.Width}）");
        Assert.True(root.Bounds.Width <= page.Bounds.Width + 0.5,
            $"内容比页面宽：root={root.Bounds.Width:0.#} page={page.Bounds.Width:0.#}（两侧会被裁掉）");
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
