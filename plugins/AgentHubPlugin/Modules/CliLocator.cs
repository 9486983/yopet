namespace AgentHubPlugin.Modules;

/// <summary>
/// 本机可执行文件探测（跨平台）——
/// 活动监测的 Agent 安装判断与 AI 来源的 agent 可用性判断共用。
/// <list type="bullet">
/// <item>Windows：按 PATHEXT（只取可直接启动的 .exe/.cmd/.bat/.com）在 PATH 里找；</item>
/// <item>macOS / Linux：在 PATH 里找带可执行位的文件；</item>
/// <item>PATH 之外再补常见安装目录（npm 全局、~/.local/bin、~/.opencode/bin 等）——
/// 从桌面图标启动的 GUI 应用拿到的 PATH 往往比终端窄（macOS 尤其明显）。</item>
/// </list>
/// </summary>
internal static class CliLocator
{
    /// <summary>可执行文件是否存在（带目录的按路径判断，否则按名称搜索）。</summary>
    public static bool CommandExists(string? command) => Resolve(command) is not null;

    /// <summary>解析可执行文件的完整路径；找不到返回 null。</summary>
    public static string? Resolve(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;

        var executable = ExpandHome(command.Trim().Trim('"'));

        // 带目录（绝对路径、相对路径、带 / 或 \）的按路径直接判断，不再拼 PATH
        if (executable.Contains(Path.DirectorySeparatorChar) || executable.Contains(Path.AltDirectorySeparatorChar))
            return IsExecutableFile(executable) ? executable : null;

        foreach (var directory in SearchDirectories())
        {
            var found = FindInDirectory(directory, executable);
            if (found != null) return found;
        }

        return null;
    }

    /// <summary>搜索目录：PATH 优先，随后是各平台常见的全局安装目录（去重、保持顺序）。</summary>
    public static IReadOnlyList<string> SearchDirectories()
    {
        var directories = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return;
            var trimmed = directory.Trim().Trim('"');
            if (trimmed.Length == 0) return;
            if (seen.Add(trimmed)) directories.Add(trimmed);
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var part in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            Add(part);

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (OperatingSystem.IsWindows())
        {
            // npm 全局安装（claude / opencode / codex 等 CLI 常落在这里）
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
        }
        else
        {
            Add(Path.Combine(home, ".local", "bin"));
            Add(Path.Combine(home, ".opencode", "bin"));
            Add(Path.Combine(home, ".claude", "local"));
            Add(Path.Combine(home, ".npm-global", "bin"));
            Add(Path.Combine(home, ".bun", "bin"));
            Add(Path.Combine(home, ".volta", "bin"));
            Add(Path.Combine(home, ".deno", "bin"));
            Add("/usr/local/bin");
            Add("/opt/homebrew/bin");
            Add("/usr/bin");

            // nvm：~/.nvm/versions/node/<version>/bin
            try
            {
                var nvmRoot = Path.Combine(home, ".nvm", "versions", "node");
                if (Directory.Exists(nvmRoot))
                {
                    foreach (var versionDir in Directory.EnumerateDirectories(nvmRoot))
                        Add(Path.Combine(versionDir, "bin"));
                }
            }
            catch (Exception)
            {
                // 枚举 nvm 目录失败不影响其它目录
            }
        }

        return directories;
    }

    private static string? FindInDirectory(string directory, string executable)
    {
        foreach (var extension in ExecutableExtensions())
        {
            var candidate = SafeCombine(directory, executable + extension);
            if (candidate != null && IsExecutableFile(candidate)) return candidate;
        }

        return null;
    }

    /// <summary>可尝试的后缀：Windows 读 PATHEXT（只保留能直接启动的脚本/可执行后缀），其它平台就是无后缀。</summary>
    private static string[] ExecutableExtensions()
    {
        if (!OperatingSystem.IsWindows())
            return [""];

        // 只用能通过 ProcessStartInfo(UseShellExecute=false) 直接启动的后缀；.ps1/.vbs 之类不在此列
        string[] allowed = [".exe", ".cmd", ".bat", ".com"];
        var pathext = Environment.GetEnvironmentVariable("PATHEXT");
        var extensions = new List<string>();

        if (!string.IsNullOrWhiteSpace(pathext))
        {
            foreach (var raw in pathext.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var normalized = raw.StartsWith('.') ? raw : "." + raw;
                if (allowed.Contains(normalized, StringComparer.OrdinalIgnoreCase)
                    && !extensions.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                    extensions.Add(normalized.ToLowerInvariant());
            }
        }

        foreach (var fallback in allowed)
        {
            if (!extensions.Contains(fallback, StringComparer.OrdinalIgnoreCase))
                extensions.Add(fallback);
        }

        // 最后再试原样名称（命令里已经带了后缀时）
        extensions.Add("");
        return extensions.ToArray();
    }

    private static bool IsExecutableFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            if (OperatingSystem.IsWindows()) return true;

            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string? SafeCombine(string directory, string fileName)
    {
        try
        {
            return Path.Combine(directory, fileName);
        }
        catch (ArgumentException)
        {
            // PATH 里有非法字符，跳过这个目录
            return null;
        }
    }

    private static string ExpandHome(string path)
    {
        if (path == "~") return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, path[2..]);
        }
        return path;
    }
}
