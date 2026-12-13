using System.Text.RegularExpressions;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// UI 归一的**机械证据**：扫源码统计「手搓布局容器」（StackPanel/Grid/Border/ScrollViewer…）
/// 的数量，并按文件设上限。新增一处就意味着有人绕过了 XAML，测试会直接红。
///
/// 这样「界面都在 XAML 里」不是我说了算，是数出来的。
/// </summary>
public class UiXamlInventoryTests
{
    private static readonly string[] BannedFactories =
    [
        "new StackPanel", "new Grid", "new Border", "new ScrollViewer",
        "new DockPanel", "new WrapPanel", "new UniformGrid",
    ];

    /// <summary>剩余手搓布局的许可配额（只减不增）。</summary>
    private static readonly Dictionary<string, int> Quota = new(StringComparer.OrdinalIgnoreCase)
    {
        // 径向菜单的扇形定位是几何计算，本来就不该进 XAML
        // 径向菜单：扇形坐标是运行时算出来的，容器本身也参与定位
        ["FileRadialMenu.cs"] = 6,
        // 选项按钮里的「标题 + 说明」两行叠放
        ["PromptDialog.cs"] = 1,
        // 固定 448×72 的状态条外壳（高度跟随动画的锚点）
        ["AgentApprovalView.cs"] = 1,
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "yopet.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void Views_do_not_add_new_hand_built_layout_containers()
    {
        var viewsDir = Path.Combine(RepoRoot(), "yopet.UI", "Views");
        Assert.True(Directory.Exists(viewsDir), $"找不到视图目录: {viewsDir}");

        var offenders = new List<string>();
        var total = 0;

        foreach (var file in Directory.GetFiles(viewsDir, "*.cs"))
        {
            var text = File.ReadAllText(file);
            var count = BannedFactories.Sum(factory => Regex.Matches(text, Regex.Escape(factory)).Count);
            if (count == 0) continue;

            total += count;
            var name = Path.GetFileName(file);
            var quota = Quota.GetValueOrDefault(name, 0);
            if (count > quota)
                offenders.Add($"{name}: {count} 处 > 配额 {quota}");
        }

        Assert.True(offenders.Count == 0,
            "新增了手搓布局容器，请改到 XAML 里（或说明理由后调整配额）：" + string.Join("；", offenders));
        Assert.True(total <= Quota.Values.Sum(), $"手搓布局总数为 {total}，超过配额总和 {Quota.Values.Sum()}");
    }

    [Fact]
    public void Every_major_view_has_a_xaml_definition()
    {
        var root = Path.Combine(RepoRoot(), "yopet.UI");
        string[] expected =
        [
            "Views/ConfirmDialogView.axaml",
            "Views/InputDialogView.axaml",
            "Views/ListDialogView.axaml",
            "Views/ListRowView.axaml",
            "Views/ListCardView.axaml",
            "Views/SettingsSectionView.axaml",
            "Views/SettingsGroupHeader.axaml",
            "Views/UnifiedSettingsView.axaml",
            "PetWindow.axaml",
        ];

        var missing = expected.Where(relative => !File.Exists(Path.Combine(root, relative))).ToArray();
        Assert.True(missing.Length == 0, "缺少 XAML 定义：" + string.Join("；", missing));
    }

    [Fact]
    public void Core_ui_has_no_hardcoded_font_sizes()
    {
        // 字号必须走 token（ArcDesignTokenKind.TypeXX），否则主题切换时大小不跟随
        var viewsDir = Path.Combine(RepoRoot(), "yopet.UI");
        var offenders = new List<string>();

        foreach (var file in Directory.GetFiles(viewsDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(file);
            if (Regex.IsMatch(text, @"FontSize\s*=\s*\d"))
                offenders.Add(Path.GetFileName(file));
        }

        Assert.True(offenders.Count == 0, "存在硬编码字号：" + string.Join("；", offenders));
    }
}
