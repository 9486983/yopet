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
}
