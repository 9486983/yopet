using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using AiQuotaPlugin.Providers;
using AiQuotaPlugin.Views;
using yopet.Sdk;
using yopet.UI.Components;

namespace yopet.Tests;

/// <summary>
/// Agent 中心（原 AgentHooksPlugin + AiQuotaPlugin + McpPlugin 合并）的入口声明回归：
/// 同一程序集里只能有一个 IPlugin 入口、权限与平台取并集后的合并声明、MCP Api 动作齐全；
/// 以及额度气泡 / 统一骨架工具（SkeletonPlaceholder）的占位形态回归。
/// </summary>
public class AgentHubPluginTests
{
    private static readonly Assembly PluginAssembly = typeof(global::AgentHubPlugin.AgentHubPlugin).Assembly;

    [Fact]
    public void Assembly_exposes_exactly_one_plugin_entry_with_merged_declaration()
    {
        var pluginTypes = PluginAssembly.GetTypes()
            .Where(type => typeof(IPlugin).IsAssignableFrom(type) && !type.IsAbstract && !type.IsInterface)
            .ToArray();

        var entry = Assert.Single(pluginTypes);
        Assert.Equal("AgentHubPlugin", entry.Name);

        var attribute = entry.GetCustomAttribute<PluginAttribute>();
        Assert.NotNull(attribute);
        Assert.Equal("Agent 中心", attribute!.Name);

        Assert.Equal(
            PluginPermissions.Network | PluginPermissions.Filesystem | PluginPermissions.Ui
                | PluginPermissions.Scheduler | PluginPermissions.Process | PluginPermissions.Clipboard,
            attribute.Permissions);
        Assert.Equal(PluginPlatforms.All, attribute.SupportedPlatforms);
    }

    [Fact]
    public void Entry_declares_quota_and_agent_status_mcp_actions()
    {
        var keys = typeof(global::AgentHubPlugin.AgentHubPlugin)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(method => method.GetCustomAttribute<McpActionAttribute>(inherit: true)?.Key)
            .Where(key => key is not null)
            .ToArray();

        Assert.Contains("get_quota", keys);
        Assert.Contains("get_agent_status", keys);
    }

    [Fact]
    public void Agent_hook_catalog_builtin_lists_all_agents_and_hook_kinds()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(global::AgentHooksPlugin.AgentHookCatalog.BuiltinJson);
        var agents = doc.RootElement.GetProperty("agents").EnumerateArray().ToList();

        Assert.Equal(
            new[] { "reasonix", "claude", "opencode", "alma", "dsh" },
            agents.Select(a => a.GetProperty("id").GetString()).ToArray());

        var dsh = agents.Single(a => a.GetProperty("id").GetString() == "dsh");
        Assert.Equal("dsh-cordis", dsh.GetProperty("hooks").GetProperty("kind").GetString());
        Assert.Equal("events-dir", dsh.GetProperty("source").GetProperty("kind").GetString());
    }

    [Fact]
    public void Cli_locator_finds_existing_executables_and_rejects_missing_ones()
    {
        Assert.True(global::AgentHubPlugin.Modules.CliLocator.CommandExists(Environment.ProcessPath!));
        Assert.False(global::AgentHubPlugin.Modules.CliLocator.CommandExists("yopet-no-such-cli-xyz"));
        Assert.False(global::AgentHubPlugin.Modules.CliLocator.CommandExists(""));
    }

    [Fact]
    public void Cli_locator_search_paths_are_platform_aware()
    {
        var directories = global::AgentHubPlugin.Modules.CliLocator.SearchDirectories();

        if (OperatingSystem.IsWindows())
        {
            var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
            Assert.Contains(directories, directory => string.Equals(directory, npm, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Assert.Contains(Path.Combine(home, ".local", "bin"), directories);
            Assert.Contains("/usr/local/bin", directories);
        }

        Assert.Equal(directories.Count, directories.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Legacy_i18n_prefixes_stay_reachable_alongside_the_hub_entries()
    {
        var zh = LoadLocalization("zh-CN.json");
        var en = LoadLocalization("en-US.json");

        foreach (var locale in new[] { zh, en })
        {
            var localization = locale.RootElement.GetProperty("Localization");
            foreach (var prefix in new[] { "AgentHubPlugin", "AgentHooksPlugin", "AiQuotaPlugin" })
                Assert.True(localization.TryGetProperty(prefix, out _), $"missing Localization.{prefix}");

            // 模块补的新词条不能只加一边
            Assert.True(localization.GetProperty("AgentHooksPlugin").TryGetProperty("MonitorOffTooltip", out _));
        }

        // 新旧两边键集合保持对称（防止漏翻）
        var hubKeysZh = KeysOf(zh, "AgentHubPlugin");
        var hubKeysEn = KeysOf(en, "AgentHubPlugin");
        Assert.Equal(hubKeysZh, hubKeysEn);
    }

    [AvaloniaFact]
    public void Quota_bubble_summary_renders_styled_cards_for_results_and_errors()
    {
        var cards = new[]
        {
            new QuotaCardData("DeepSeek", "🐳", "正常", QuotaHealth.Ok,
                "¥12.34", "余额", null, Array.Empty<QuotaMetric>(), "—", null),
            new QuotaCardData("OpenCode Go", "🤖", "正常", QuotaHealth.Warning,
                "68%", "本月已用", 68,
                new[] { new QuotaMetric("5h", 45, "12-22 14:00") }, "12-31 23:59", null),
            new QuotaCardData("Broken", "❌", "错误", QuotaHealth.Critical,
                "—", "", null, Array.Empty<QuotaMetric>(), "—", "network down"),
        };

        var root = QuotaCardFactory.BuildBubbleSummary(cards, key => key);
        var texts = CollectTexts(root).ToArray();

        Assert.Contains("DeepSeek", texts);
        Assert.Contains("¥12.34", texts);
        Assert.Contains("68%", texts);
        Assert.Contains("network down", texts);
    }

    [AvaloniaFact]
    public void Quota_bubble_skeleton_matches_content_rows_without_avatar_and_is_not_clipped()
    {
        var content = QuotaCardFactory.BuildBubbleSkeleton();
        var surface = new Border { Width = 220, Padding = new Thickness(12, 10), Child = content };
        var window = ShowInWindow(surface, width: 300, height: 600);
        try
        {
            // 结构对齐真实行但更稀疏：两行来源占位，每行 = 主行 / 副行 / 进度条 三段
            var root = Assert.IsType<StackPanel>(content);
            var rows = root.Children.OfType<StackPanel>().ToArray();
            Assert.Equal(2, rows.Length);
            Assert.All(rows, row => Assert.Equal(3, row.Children.Count));

            // 真实内容没有头像，也不再退回带圆形头像的通用 Skeleton 控件
            Assert.DoesNotContain(
                content.GetVisualDescendants().OfType<TKCode.Arc.Skeleton>(),
                skeleton => skeleton.IsAvatarVisible);

            // 占位块不能越过内容底边（以前写死高度导致底部被裁掉）
            AssertNoChildOverflows(content, "quota bubble");
        }
        finally
        {
            window.Close();
        }
    }

    // ──────────────────────────────────────────────
    //  统一骨架工具（SkeletonPlaceholder）
    // ──────────────────────────────────────────────

    public static TheoryData<string> SkeletonKinds => new() { "cards", "rows", "compact" };

    [AvaloniaTheory]
    [MemberData(nameof(SkeletonKinds))]
    public void Skeleton_kinds_fit_their_container_without_clipping(string kind)
    {
        Control skeleton = kind switch
        {
            "cards" => SkeletonPlaceholder.Cards(86, 136),
            "rows" => SkeletonPlaceholder.Rows(5, 34),
            _ => SkeletonPlaceholder.CompactRows(3),
        };

        var window = ShowInWindow(skeleton);
        try
        {
            AssertNoChildOverflows(skeleton, kind);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Skeleton_fixed_width_blocks_are_left_aligned_like_real_content()
    {
        Assert.Equal(HorizontalAlignment.Left, SkeletonPlaceholder.Block(104, 18).HorizontalAlignment);

        // 卡片主指标（￥90.05 / 64% 的位置）要和标题行左侧那块对齐在同一条左边线上
        var cards = SkeletonPlaceholder.Cards(136);
        var window = ShowInWindow(cards);
        try
        {
            var card = Assert.IsType<YopetSurface>(Assert.IsType<StackPanel>(cards).Children[0]);
            var content = Assert.IsType<StackPanel>(card.Child);
            var headerLeft = Assert.IsType<Border>(Assert.IsType<Grid>(content.Children[0]).Children[0]);
            var primary = Assert.IsType<Border>(content.Children[1]);

            var headerLeftX = headerLeft.TranslatePoint(new Point(0, 0), card)!.Value.X;
            var primaryX = primary.TranslatePoint(new Point(0, 0), card)!.Value.X;
            Assert.Equal(headerLeftX, primaryX, precision: 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Skeleton_row_only_splits_into_two_blocks_when_there_is_a_far_right_value()
    {
        Assert.Single(Assert.IsType<Grid>(SkeletonPlaceholder.Row(72)).Children);
        Assert.Equal(2, Assert.IsType<Grid>(SkeletonPlaceholder.Row(72, 44, 10)).Children.Count);
    }

    /// <summary>把内容放进真实窗口完成一次布局（骨架类测试共用）。</summary>
    private static Window ShowInWindow(Control content, double width = 320, double height = 800)
    {
        var window = new Window { Width = width, Height = height, Content = content };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window;
    }

    /// <summary>断言每个占位块都完整落在自己的父容器里（不越过容器底边）。</summary>
    private static void AssertNoChildOverflows(Control root, string context)
    {
        foreach (var container in root.GetVisualDescendants().OfType<Control>())
        {
            if (container.Bounds.Height <= 0) continue;
            if (container is not Panel && container is not Decorator) continue;

            foreach (var child in container.GetVisualChildren().OfType<Control>())
            {
                if (child.Bounds.Height <= 0) continue;

                Assert.True(
                    child.Bounds.Bottom <= container.Bounds.Height + 0.5,
                    $"{context}: {child.GetType().Name} bottom {child.Bounds.Bottom:0.##} exceeds {container.GetType().Name} height {container.Bounds.Height:0.##}");
            }
        }
    }

    private static IEnumerable<string?> CollectTexts(Control root)
    {
        if (root is TextBlock block)
            yield return block.Text;

        switch (root)
        {
            case Panel panel:
                foreach (var child in panel.Children)
                    if (child is Control panelChild)
                        foreach (var text in CollectTexts(panelChild))
                            yield return text;
                break;
            case Decorator decorator when decorator.Child is Control decoratorChild:
                foreach (var text in CollectTexts(decoratorChild))
                    yield return text;
                break;
            case ContentControl content when content.Content is Control contentChild:
                foreach (var text in CollectTexts(contentChild))
                    yield return text;
                break;
        }
    }

    private static System.Text.Json.JsonDocument LoadLocalization(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "yopet.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        var path = Path.Combine(dir!.FullName, "yopet", "I18n", fileName);
        Assert.True(File.Exists(path), $"missing {path}");
        return System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
    }

    private static string[] KeysOf(System.Text.Json.JsonDocument document, string section) =>
        document.RootElement.GetProperty("Localization").GetProperty(section)
            .EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray();
}
