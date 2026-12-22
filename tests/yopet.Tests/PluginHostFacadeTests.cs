using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Services;

namespace yopet.Tests;

/// <summary>
/// 宿主门面回归测试：拆分协作者后设置转发、会话与文件动作激活等行为保持不变。
/// </summary>
public class PluginHostFacadeTests
{
    private sealed class FakeConfig : IConfigService
    {
        public AppConfig Config { get; } = new();
        public void Save() { }
        public string? GetPluginValue(string key) => null;
        public void SetPluginValue(string key, string value) { }
        public void SetPluginValuesBatch(IEnumerable<KeyValuePair<string, string?>> values) { }
    }

    private static PluginHostImpl CreateHost(IConfigService config) =>
        new(config, NullPluginScheduler.Instance, NullPluginLogger.Instance,
            NullLocalizer.Instance, new PluginEventBus(), null!);

    [Fact]
    public void Font_family_setting_is_trimmed_persisted_and_forwarded_to_ui_callback()
    {
        var config = new FakeConfig();
        var host = CreateHost(config);
        string? applied = null;
        host.OnApplyFontFamily = family => applied = family;

        host.SetFontFamily("  Segoe UI  ");

        Assert.Equal("Segoe UI", config.Config.FontFamily);
        Assert.Equal("Segoe UI", host.GetFontFamily());
        Assert.Equal("Segoe UI", applied);

        host.SetFontFamily("   ");
        Assert.Equal("", host.GetFontFamily());
        Assert.Equal("", applied);
    }

    [Fact]
    public void Starting_session_activates_matching_file_action_and_end_clears_it()
    {
        var host = CreateHost(new FakeConfig());
        var started = 0;
        var ended = 0;
        host.OnSessionStarted = _ => started++;
        host.OnSessionEnded = () => ended++;

        host.RegisterAction(new PluginAction
        {
            Name = "QuickNotes",
            Target = ActionTarget.RadialMenu,
            FileCallback = _ => Task.CompletedTask,
        });

        var session = host.StartSession("quicknotes");

        Assert.Same(session, host.CurrentSession);
        Assert.NotNull(host.ActivatedAction);
        Assert.Equal("QuickNotes", host.ActivatedAction!.Name);
        Assert.Equal(1, started);

        session.Cancel();

        Assert.Null(host.CurrentSession);
        Assert.Null(host.ActivatedAction);
        Assert.Equal(1, ended);
    }

    [Fact]
    public void Show_thought_priority_overload_forwards_flag_or_falls_back()
    {
        var host = CreateHost(new FakeConfig());
        var plain = new List<string>();
        host.OnShowThought = (title, text) => plain.Add($"{title}:{text}");

        host.ShowThought("A", "one");
        host.ShowThought("B", "two", prioritize: true);
        Assert.Equal(new[] { "A:one", "B:two" }, plain);

        var prioritized = new List<string>();
        host.OnShowThoughtWithPriority = (title, text, flag) =>
            prioritized.Add($"{title}:{text}:{flag}");
        host.ShowThought("C", "three", prioritize: true);
        host.ShowThought("D", "four", prioritize: false);

        Assert.Equal(new[] { "C:three:True", "D:four:False" }, prioritized);
    }

    [AvaloniaFact]
    public void Bubble_content_is_forwarded_with_title_and_duration()
    {
        var host = CreateHost(new FakeConfig());
        Control? seen = null;
        string? seenTitle = null;
        TimeSpan? seenDuration = null;
        host.OnShowBubbleContent = (content, title, duration) =>
        {
            seen = content;
            seenTitle = title;
            seenDuration = duration;
        };

        var content = new Border();
        var duration = TimeSpan.FromSeconds(8);
        host.ShowBubbleContent(content, "📊 额度", duration);

        Assert.Same(content, seen);
        Assert.Equal("📊 额度", seenTitle);
        Assert.Equal(duration, seenDuration);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => host.ShowBubbleContent(content, duration: TimeSpan.Zero));
    }

    [AvaloniaFact]
    public void Bubble_content_priority_overload_forwards_flag_or_falls_back()
    {
        var host = CreateHost(new FakeConfig());
        var fallback = new List<string>();
        host.OnShowBubbleContent = (_, title, _) => fallback.Add(title ?? "");

        var content = new Border();
        host.ShowBubbleContent(content, "A", TimeSpan.FromSeconds(8), prioritize: true);
        Assert.Equal(new[] { "A" }, fallback);

        var prioritized = new List<string>();
        host.OnShowBubbleContentWithPriority = (_, title, _, prioritize) =>
            prioritized.Add($"{title}:{prioritize}");
        host.ShowBubbleContent(content, "B", TimeSpan.FromSeconds(8), prioritize: true);
        host.ShowBubbleContent(content, "C", TimeSpan.FromSeconds(8), prioritize: false);

        Assert.Equal(new[] { "B:True", "C:False" }, prioritized);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => host.ShowBubbleContent(content, "D", TimeSpan.Zero, prioritize: true));
    }
}
