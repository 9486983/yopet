using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// 架构护栏：依赖方向、插件工程约定与目录职责，防止后续迭代把分层重新揉回一起。
/// </summary>
public class ArchitectureTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "yopet.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("找不到解决方案根目录（yopet.sln）");
    }

    private static Assembly LoadHostAssembly(string name) => Assembly.Load(name);

    private static string[] ReferencedNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(name => name.Name ?? "").ToArray();

    [Fact]
    public void Core_has_no_host_or_ui_dependencies()
    {
        var names = ReferencedNames(LoadHostAssembly("yopet.Core"));
        Assert.DoesNotContain(names, name => name.StartsWith("Avalonia", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name.StartsWith("yopet.", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("yopet.Sdk", "yopet.Services")]
    [InlineData("yopet.Sdk", "yopet.ViewModels")]
    [InlineData("yopet.Sdk", "yopet.UI")]
    [InlineData("yopet.Services", "yopet.UI")]
    [InlineData("yopet.Services", "yopet.ViewModels")]
    [InlineData("yopet.ViewModels", "yopet.UI")]
    public void Layers_only_depend_downward(string assemblyName, string forbiddenReference)
    {
        var names = ReferencedNames(LoadHostAssembly(assemblyName));
        Assert.DoesNotContain(forbiddenReference, names, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Host_services_are_grouped_by_responsibility_folders()
    {
        var servicesRoot = Path.Combine(RepoRoot, "yopet.Services");
        var rootFiles = Directory.GetFiles(servicesRoot, "*.cs", SearchOption.TopDirectoryOnly);
        Assert.Empty(rootFiles);

        foreach (var folder in new[]
                 {
                     "Configuration", "DependencyInjection", "Events", "Localization",
                     "Logging", "Petdex", "PluginHosting", "Scheduling", "Sessions",
                 })
        {
            var path = Path.Combine(servicesRoot, folder);
            Assert.True(Directory.Exists(path), $"缺少职责目录: {folder}");
            Assert.NotEmpty(Directory.GetFiles(path, "*.cs", SearchOption.TopDirectoryOnly));
        }
    }

    [Fact]
    public void Build_foundation_centralizes_common_properties_and_package_versions()
    {
        var packages = XDocument.Load(Path.Combine(RepoRoot, "Directory.Packages.props"));
        Assert.Contains(packages.Descendants("ManagePackageVersionsCentrally"),
            element => element.Value.Equals("true", StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(packages.Descendants("PackageVersion"));

        var buildProps = XDocument.Load(Path.Combine(RepoRoot, "Directory.Build.props"));
        var targetFramework = buildProps.Descendants("TargetFramework").Single().Value;
        Assert.Equal("net10.0", targetFramework);

        Assert.True(File.Exists(Path.Combine(RepoRoot, "plugins", "Directory.Build.props")));
        Assert.True(File.Exists(Path.Combine(RepoRoot, "plugins", "Directory.Build.targets")));
    }

    [Fact]
    public void Plugin_projects_use_shared_build_pipeline_without_manual_copy_targets_or_versions()
    {
        var pluginCsprojs = Directory
            .GetFiles(Path.Combine(RepoRoot, "plugins"), "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                           && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToArray();

        Assert.NotEmpty(pluginCsprojs);
        foreach (var path in pluginCsprojs)
        {
            var xml = XDocument.Load(path);
            Assert.DoesNotContain(xml.Descendants("Target"), target =>
                string.Equals((string?)target.Attribute("Name"), "CopyToPlugins", StringComparison.Ordinal));
            Assert.DoesNotContain(xml.Descendants("PackageReference"),
                reference => reference.Attribute("Version") is not null);

            var projectRefs = xml.Descendants("ProjectReference")
                .Select(reference => (string?)reference.Attribute("Include") ?? "")
                .ToArray();
            Assert.DoesNotContain(projectRefs, reference =>
                reference.EndsWith("yopet.Sdk.csproj", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(projectRefs, reference =>
                reference.Contains("yopet.Services", StringComparison.OrdinalIgnoreCase)
                || reference.Contains("yopet.ViewModels", StringComparison.OrdinalIgnoreCase)
                || reference.Contains("yopet.Core", StringComparison.OrdinalIgnoreCase));
        }

        // SDK 引用与插件输出管线都由 plugins/Directory.Build.* 统一提供
        var sharedProps = XDocument.Load(Path.Combine(RepoRoot, "plugins", "Directory.Build.props"));
        Assert.Contains(sharedProps.Descendants("ProjectReference"), reference =>
            ((string?)reference.Attribute("Include") ?? "").EndsWith("yopet.Sdk.csproj", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Host_paths_are_centralized_in_AppPaths()
    {
        Assert.EndsWith(Path.Combine("yopet", "config.json"), AppPaths.ConfigFile);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "plugins", "logs"), AppPaths.LogsDirectory);
        Assert.EndsWith("plugins", AppPaths.PluginDirectory);

        var hostRoots = new[]
        {
            Path.Combine(RepoRoot, "yopet"),
            Path.Combine(RepoRoot, "yopet.Services"),
        };
        var appPathsFile = Path.Combine(RepoRoot, "yopet.Services", "Configuration", "AppPaths.cs");

        foreach (var file in hostRoots
                     .SelectMany(root => Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                                    && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                                    && !string.Equals(path, appPathsFile, StringComparison.OrdinalIgnoreCase)))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("SpecialFolder.LocalApplicationData", text, StringComparison.Ordinal);
            Assert.DoesNotContain("SpecialFolder.ApplicationData", text, StringComparison.Ordinal);
            Assert.DoesNotContain("SpecialFolder.UserProfile", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void App_platform_adapters_live_under_platform_folder()
    {
        var appDir = Path.Combine(RepoRoot, "yopet");
        Assert.True(File.Exists(Path.Combine(appDir, "Platform", "AvaloniaDispatcherService.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "Platform", "ScrollFadeBehavior.cs")));
        Assert.False(File.Exists(Path.Combine(appDir, "AvaloniaDispatcherService.cs")));
    }
}
