using System.Diagnostics;

namespace Automation.Scripts;

/// <summary>
/// 脚本解释器解析 —— 优先用户配置路径，其次 PATH 探测，最后回退常见安装位置。
/// 跨平台注意：Windows 专属回退候选（注册表外的标准目录）在非 Windows 上会因 File.Exists 返回 false 而自动跳过。
/// </summary>
internal static class ScriptInterpreterResolver
{
    public static async Task<string?> ResolvePythonAsync(string? configured)
    {
        if (IsUsableExecutable(configured)) return configured;

        if (await CanRunAsync("py", "-3 --version")) return "py";
        if (await CanRunAsync("python", "--version")) return "python";
        if (await CanRunAsync("python3", "--version")) return "python3";

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            @"C:\Python312\python.exe",
            @"C:\Python311\python.exe",
            @"C:\Python310\python.exe",
            @"C:\Python39\python.exe",
            @"C:\Python38\python.exe",
            Path.Combine(localAppData, "Programs", "Python", "Python312", "python.exe"),
            Path.Combine(localAppData, "Programs", "Python", "Python311", "python.exe"),
            Path.Combine(localAppData, "Programs", "Python", "Python310", "python.exe"),
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    public static async Task<string?> ResolvePowerShellAsync(string? configured)
    {
        if (IsUsableExecutable(configured)) return configured;

        if (await CanRunAsync("pwsh", "-NoProfile -Command exit")) return "pwsh";
        if (await CanRunAsync("powershell", "-NoProfile -Command exit")) return "powershell";

        var legacy = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(legacy) ? legacy : null;
    }

    public static async Task<string?> ResolveBashAsync(string? configured)
    {
        if (IsUsableExecutable(configured)) return configured;

        if (await CanRunAsync("bash", "--version")) return "bash";

        var candidates = new[]
        {
            @"C:\Program Files\Git\bin\bash.exe",
            @"C:\Program Files\Git\usr\bin\bash.exe",
            @"C:\Program Files (x86)\Git\bin\bash.exe",
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    public static async Task<string?> ResolveNodeAsync(string? configured)
    {
        if (IsUsableExecutable(configured)) return configured;

        if (await CanRunAsync("node", "--version")) return "node";

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            Path.Combine(programFiles, "nodejs", "node.exe"),
            Path.Combine(localAppData, "Programs", "nodejs", "node.exe"),
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    private static bool IsUsableExecutable(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    private static async Task<bool> CanRunAsync(string fileName, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            });
            if (process == null) return false;

            using var cts = new CancellationTokenSource(3000);
            await process.WaitForExitAsync(cts.Token);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
