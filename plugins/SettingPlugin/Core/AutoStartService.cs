using System.Diagnostics;

namespace SettingPlugin.Core;

/// <summary>
/// 开机自启动 —— 跨平台实现：
/// Windows 注册表 HKCU\...\Run / macOS ~/Library/LaunchAgents plist / Linux ~/.config/autostart
/// </summary>
internal static class AutoStartService
{
    private const string EntryName = "yopet";

    private static string ExecutablePath =>
        Environment.ProcessPath ?? Environment.GetCommandLineArgs()[0];

    public static bool IsEnabled()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser
                    .OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                var value = key?.GetValue(EntryName) as string;
                return !string.IsNullOrEmpty(value);
            }
            if (OperatingSystem.IsMacOS())
                return File.Exists(MacPlistPath);
            if (OperatingSystem.IsLinux())
                return File.Exists(LinuxDesktopPath);
        }
        catch { /* 读取失败按未启用处理 */ }
        return false;
    }

    public static void Enable()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser
                    .OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
                key?.SetValue(EntryName, $"\"{ExecutablePath}\"");
            }
            else if (OperatingSystem.IsMacOS())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(MacPlistPath)!);
                File.WriteAllText(MacPlistPath, BuildPlist());
            }
            else if (OperatingSystem.IsLinux())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LinuxDesktopPath)!);
                File.WriteAllText(LinuxDesktopPath,
                    "[Desktop Entry]\n" +
                    "Type=Application\n" +
                    "Name=yopet\n" +
                    $"Exec={ExecutablePath}\n" +
                    "X-GNOME-Autostart-enabled=true\n");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"设置自启动失败: {ex.Message}");
        }
    }

    public static void Disable()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser
                    .OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
                key?.DeleteValue(EntryName, throwOnMissingValue: false);
            }
            else if (OperatingSystem.IsMacOS() && File.Exists(MacPlistPath))
            {
                File.Delete(MacPlistPath);
            }
            else if (OperatingSystem.IsLinux() && File.Exists(LinuxDesktopPath))
            {
                File.Delete(LinuxDesktopPath);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"关闭自启动失败: {ex.Message}");
        }
    }

    private static string MacPlistPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "LaunchAgents", "com.yopet.app.plist");

    private static string LinuxDesktopPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".config", "autostart", "yopet.desktop");

    private static string BuildPlist() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" " +
        "\"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
        "<plist version=\"1.0\">\n" +
        "<dict>\n" +
        "    <key>Label</key>\n" +
        "    <string>com.yopet.app</string>\n" +
        "    <key>ProgramArguments</key>\n" +
        "    <array>\n" +
        $"        <string>{ExecutablePath}</string>\n" +
        "    </array>\n" +
        "    <key>RunAtLoad</key>\n" +
        "    <true/>\n" +
        "</dict>\n" +
        "</plist>\n";
}
