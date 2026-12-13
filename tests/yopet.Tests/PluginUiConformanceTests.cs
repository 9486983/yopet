using System.Text.RegularExpressions;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// 插件页面的 UI 规范守卫。
///
/// 真实事故：Bookshelf 页自己造了一张 <c>YopetDialogCard</c>，还把「纸张色」刷在外壳背景上，
/// 结果 App 切成深色主题后，这一页仍然是白底 —— 因为外壳背景不归页面管。
/// 规范只有一条：**外壳由宿主统一提供，页面只声明内容**（<c>IDialogPage</c>）。
/// </summary>
public class PluginUiConformanceTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "yopet.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("找不到仓库根目录");
    }

    private static IEnumerable<string> PluginSources(string pattern)
    {
        var plugins = Path.Combine(RepoRoot, "plugins");
        if (!Directory.Exists(plugins)) yield break;

        foreach (var file in Directory.EnumerateFiles(plugins, pattern, SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(plugins, file);
            if (relative.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                relative.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;

            yield return file;
        }
    }

    [Fact]
    public void Plugin_pages_do_not_build_their_own_dialog_shell()
    {
        var offenders = PluginSources("*.axaml")
            .Where(file => File.ReadAllText(file).Contains("YopetDialogCard", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(RepoRoot, file))
            .ToList();

        Assert.True(offenders.Count == 0,
            "插件页面不要自建外壳（圆角/背景/标题行都由宿主 DialogPageHost 提供）：\n" +
            string.Join("\n", offenders));
    }

    [Fact]
    public void Plugin_pages_do_not_paint_the_shell_background()
    {
        var pattern = new Regex(@"\bCard\.Background\s*=|_shell[!]?\s*\.Background\s*=", RegexOptions.Compiled);

        var offenders = PluginSources("*.cs")
            .Where(file => pattern.IsMatch(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(RepoRoot, file))
            .ToList();

        Assert.True(offenders.Count == 0,
            "外壳背景由 Arc token 决定（深色主题必须跟着变），页面只能画自己的内容区：\n" +
            string.Join("\n", offenders));
    }
}
