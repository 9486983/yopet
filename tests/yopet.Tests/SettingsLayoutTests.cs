using System.Text;
using Avalonia;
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

public class SettingsLayoutTests
{
    private sealed class FakeConfig : IConfigService
    {
        public AppConfig Config { get; } = new();
        public void Save() { }
        public string? GetPluginValue(string key) => null;
        public void SetPluginValue(string key, string value) { }
        public void SetPluginValuesBatch(IEnumerable<KeyValuePair<string, string?>> values) { }
    }

    [AvaloniaFact]
    public void Settings_fields_do_not_overlap()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var loader = new PluginLoader(services, NullPluginScheduler.Instance);
        var host = new PluginHostImpl(new FakeConfig(), NullPluginScheduler.Instance,
            NullPluginLogger.Instance, NullLocalizer.Instance, new PluginEventBus(), loader);
        host.RegisterConfig(new PluginConfigSection
        {
            Key = "health", Title = "Health", Emoji = "❤️",
            Fields =
            [
                new() { Key = "enabled", Label = "Enable health reminders", Type = PluginConfigFieldType.Boolean, DefaultValue = "true" },
                new() { Key = "sit", Label = "Sit interval (min)", Type = PluginConfigFieldType.Number, DefaultValue = "45" },
                new() { Key = "eye", Label = "Eye interval (min)", Type = PluginConfigFieldType.Number, DefaultValue = "20" },
                new() { Key = "water", Label = "Hydration interval (min)", Type = PluginConfigFieldType.Number, DefaultValue = "60" },
                new() { Key = "name", Label = "Name", Type = PluginConfigFieldType.String, DefaultValue = "x" },
            ],
        }, null);

        var page = new yopet.UI.Views.UnifiedSettingsView(host);
        var card = (yopet.UI.Components.YopetDialogCard)global::yopet.UI.Components.DialogPageHost.Prepare(page, "Settings Center");
        var window = new Window { Width = card.Width, Height = card.Height, Content = card };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var fields = page.GetVisualDescendants()
            .Where(c => c is TKCode.Arc.NumberField or TKCode.Arc.Input or TKCode.Arc.Select or TKCode.Arc.Switch)
            .OfType<Control>()
            .Select(c => new { Type = c.GetType().Name, Top = c.TranslatePoint(default, page)!.Value.Y, Height = c.Bounds.Height, Needs = c.DesiredSize.Height })
            .OrderBy(f => f.Top)
            .ToList();

        var overlaps = new List<string>();
        for (var i = 1; i < fields.Count; i++)
        {
            if (fields[i].Top < fields[i - 1].Top + fields[i - 1].Height - 0.5)
                overlaps.Add($"{fields[i - 1].Type}({fields[i - 1].Top:0.#}+{fields[i - 1].Height:0.#}) 与 {fields[i].Type}({fields[i].Top:0.#})");
        }

        var tooTall = fields.Where(f => f.Height > 64).Select(f => $"{f.Type} h={f.Height:0.#}").ToList();

        // 控件被硬压高度时，模板里的标签会溢出到框上（真实事故：数字框叠成一坨）。
        // 判据：实际高度不能小于它自己要求的高度。
        var squeezed = fields.Where(f => f.Needs > f.Height + 4.5)
            .Select(f => $"{f.Type} needs={f.Needs:0.#} got={f.Height:0.#}").ToList();

        window.Close();

        // 强制 Height 会把模板内的标签压到输入框上（真实事故：三行数字框叠在一起）
        Assert.Empty(overlaps);
        Assert.Empty(tooTall);
        Assert.Empty(squeezed);
    }
}
