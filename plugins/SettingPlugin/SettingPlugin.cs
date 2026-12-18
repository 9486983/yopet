using System.Diagnostics;
using Avalonia.Media;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.UI.Views;

namespace SettingPlugin;

[Plugin("设置", Version = "1.0.0",
    Description = "开机自启、动画速度、字体、主题与插件列表管理",
    Permissions = PluginPermissions.Filesystem | PluginPermissions.Process | PluginPermissions.Ui)]
public class SettingPlugin : PluginBase
{
    public SettingPlugin(PluginContext context) : base(context)
    {
    }

    private const string KeyAutoStart = "st_auto_start";
    private const string KeyAnimSpeed = "st_anim_speed";
    private const string KeyMotionLevel = "st_motion_level";
    private const string KeyTheme = "st_theme";
    private const string KeyPermissionPolicy = "st_permission_policy";
    private const string KeyLanguage = "st_language";
    private const string KeyFontFamily = "st_font_family";

    private IPluginHost? _host;
    private PluginConfigSection? _section;

    public override string Name => T("Name");

    public override string Description => T("Description");

    public override async Task InitializeAsync(IPluginHost host)
    {
        _host = host;
        await base.InitializeAsync(host);

        // ── 配置表单 ──
        _section = new PluginConfigSection
        {
            Key = "setting",
            Title = T("Name"),
            Emoji = "⚙️",
            Fields = new()
            {
                new()
                {
                    Key = KeyAutoStart,
                    Label = T("AutoStartLabel"),
                    Type = PluginConfigFieldType.Boolean,
                    DefaultValue = AutoStartHelper.IsEnabled() ? "true" : "false",
                    Description = T("AutoStartDesc"),
                },
                new()
                {
                    Key = KeyFontFamily,
                    Label = T("FontFamilyLabel"),
                    Type = PluginConfigFieldType.Dropdown,
                    DefaultValue = host.GetFontFamily(),
                    Options = BuildFontOptions(host.GetFontFamily()),
                    Description = T("FontFamilyDesc"),
                },
                new()
                {
                    Key = KeyAnimSpeed,
                    Label = T("AnimSpeedLabel"),
                    Type = PluginConfigFieldType.Number,
                    DefaultValue = host.GetAnimationSpeedMs().ToString("0"),
                    MinValue = 30, MaxValue = 300,
                    Description = T("AnimSpeedDesc"),
                },
                new()
                {
                    Key = KeyMotionLevel,
                    Label = T("MotionLevelLabel"),
                    Type = PluginConfigFieldType.Dropdown,
                    DefaultValue = host.GetMotionLevel(),
                    Options = BuildMotionLevelOptions(),
                    Description = T("MotionLevelDesc"),
                },
                new()
                {
                    Key = KeyLanguage,
                    Label = T("LanguageLabel"),
                    Type = PluginConfigFieldType.Dropdown,
                    DefaultValue = host.GetLanguage(),
                    Options = new()
                    {
                        new() { Label = "简体中文", Value = "zh-CN" },
                        new() { Label = "English", Value = "en-US" },
                    },
                    Description = T("LanguageDesc"),
                },
                new()
                {
                    Key = KeyPermissionPolicy,
                    Label = "插件权限策略",
                    Type = PluginConfigFieldType.Dropdown,
                    DefaultValue = "Warn",
                    Options = new()
                    {
                        new() { Label = "仅告警（默认）", Value = "Warn" },
                        new() { Label = "拒绝加载越权插件", Value = "Block" },
                        new() { Label = "不核验", Value = "Off" },
                    },
                    Description = "重启生效：Block 会拒绝加载「声明之外还引用了进程/文件/网络」的插件。",
                },
            },
        };
        host.RegisterConfig(_section, Name);

        // ── 首次同步主程序当前值到插件配置（未设置过时） ──
        if (host.GetConfig(KeyAutoStart) == null)
            host.SetConfig(KeyAutoStart, AutoStartHelper.IsEnabled() ? "true" : "false");
        if (host.GetConfig(KeyAnimSpeed) == null)
            host.SetConfig(KeyAnimSpeed, host.GetAnimationSpeedMs().ToString("0"));
        if (host.GetConfig(KeyMotionLevel) == null)
            host.SetConfig(KeyMotionLevel, host.GetMotionLevel());
        if (host.GetConfig(KeyTheme) == null)
            host.SetConfig(KeyTheme, host.GetDarkTheme() ? "dark" : "light");
        if (host.GetConfig(KeyLanguage) == null)
            host.SetConfig(KeyLanguage, host.GetLanguage());
        if (host.GetConfig(KeyFontFamily) == null)
            host.SetConfig(KeyFontFamily, host.GetFontFamily());

        // ── 右键菜单入口 ──
        host.RegisterAction(new PluginAction
        {
            Name = T("SettingsCenter"),
            Emoji = "⚙️",
            Group = T("Group"),
            Description = T("SettingsCenterDesc"),
            Display = LocalizedDisplay.Of(
                name: () => T("SettingsCenter"),
                group: () => T("Group"),
                description: () => T("SettingsCenterDesc")),
            Target = ActionTarget.ContextMenu,
            Callback = async () => await ShowUnifiedSettingsAsync(host),
        });

        host.RegisterAction(new PluginAction
        {
            Name = T("PluginList"),
            Emoji = "🧩",
            Group = T("Group"),
            Display = LocalizedDisplay.Of(name: () => T("PluginList"), group: () => T("Group")),
            Target = ActionTarget.ContextMenu,
            Callback = () => ShowPluginListAsync(host),
        });

        // ── 配置变更即时生效 ──
        host.ConfigValueChanged += OnConfigChanged;
        host.LanguageChanged += OnLanguageChanged;

        Logger.Info("设置插件已加载");
    }

    private async Task ShowUnifiedSettingsAsync(IPluginHost host)
    {
        await host.ShowCustomViewAsync(new UnifiedSettingsView(host), T("SettingsCenter"));
    }

    private async Task ShowPluginListAsync(IPluginHost host)
    {
        var config = new ListDialogConfig
        {
            Title = T("PluginList"),
            Emoji = "🧩",
            Columns = new()
            {
                new() { Key = "name", Header = T("ColPlugin") },
                new() { Key = "status", Header = T("ColStatus") },
                new() { Key = "perms", Header = T("ColPermissions") },
                new() { Key = "desc", Header = T("ColDesc") },
            },
            DataSource = () => Task.FromResult(
                host.LoadedPlugins.Select(p => new Dictionary<string, string>
                {
                    ["name"] = $"{p.Name}  v{p.Version}",
                    // 健康信息：初始化耗时或失败原因（插件列表即最小的「健康页」）
                    ["status"] = p.Error is null
                        ? $"✅ {p.InitMs:F0}ms"
                        : $"❌ {p.Error}",
                    ["perms"] = string.IsNullOrEmpty(p.UndeclaredPermissionsText)
                        ? p.PermissionsText
                        : $"{p.PermissionsText} ⚠{p.UndeclaredPermissionsText}",
                    ["desc"] = p.Description,
                }).ToList()),
        };
        await host.ShowListDialog(config);
    }

    private void OnLanguageChanged(object? sender, string cultureName)
    {
        RefreshSectionLabels();
    }

    private void RefreshSectionLabels()
    {
        var section = _section;
        if (section == null) return;

        var name = T("Name");
        section.Title = name;
        section.PluginName = name;

        foreach (var field in section.Fields)
        {
            switch (field.Key)
            {
                case KeyAutoStart:
                    field.Label = T("AutoStartLabel");
                    field.Description = T("AutoStartDesc");
                    break;
                case KeyAnimSpeed:
                    field.Label = T("AnimSpeedLabel");
                    field.Description = T("AnimSpeedDesc");
                    break;
                case KeyMotionLevel:
                    field.Label = T("MotionLevelLabel");
                    field.Description = T("MotionLevelDesc");
                    field.Options = BuildMotionLevelOptions();
                    break;
                case KeyLanguage:
                    field.Label = T("LanguageLabel");
                    field.Description = T("LanguageDesc");
                    break;
                case KeyFontFamily:
                    field.Label = T("FontFamilyLabel");
                    field.Description = T("FontFamilyDesc");
                    field.Options = BuildFontOptions(_host?.GetFontFamily() ?? "");
                    break;
            }
        }
    }

    /// <summary>动效等级选项（值固定为 full / reduced / off，标签跟着语言切换）。</summary>
    private List<PluginConfigOption> BuildMotionLevelOptions() =>
    [
        new() { Label = T("MotionFull"), Value = "full" },
        new() { Label = T("MotionReduced"), Value = "reduced" },
        new() { Label = T("MotionOff"), Value = "off" },
    ];

    /// <summary>系统字体列表 + 「默认」选项；字体很多时由下拉自己滚动。</summary>
    private List<PluginConfigOption> BuildFontOptions(string current)
    {
        var options = new List<PluginConfigOption>
        {
            new() { Label = T("FontDefault"), Value = "" },
        };

        try
        {
            var names = FontManager.Current.SystemFonts
                .Select(font => font.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase);

            foreach (var name in names)
                options.Add(new() { Label = name, Value = name });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"读取系统字体失败: {ex.Message}");
        }

        if (!string.IsNullOrWhiteSpace(current)
            && options.All(option => !string.Equals(option.Value, current, StringComparison.OrdinalIgnoreCase)))
        {
            options.Add(new() { Label = current, Value = current });
        }

        return options;
    }

    private void OnConfigChanged(object? sender, string key)
    {
        var host = _host;
        if (host == null) return;

        switch (key)
        {
            case KeyAutoStart:
                if (host.GetConfig(KeyAutoStart) == "true")
                    AutoStartHelper.Enable();
                else
                    AutoStartHelper.Disable();
                break;

            case KeyAnimSpeed:
                if (double.TryParse(host.GetConfig(KeyAnimSpeed), out var ms))
                    host.SetAnimationSpeedMs(ms);
                break;

            case KeyMotionLevel:
                host.SetMotionLevel(host.GetConfig(KeyMotionLevel) ?? "full");
                break;

            case KeyLanguage:
                var lang = host.GetConfig(KeyLanguage);
                if (!string.IsNullOrWhiteSpace(lang)
                    && !string.Equals(lang, host.GetLanguage(), StringComparison.OrdinalIgnoreCase))
                    host.SetLanguage(lang);
                break;

            case KeyFontFamily:
                host.SetFontFamily(host.GetConfig(KeyFontFamily) ?? "");
                break;
        }
    }

    public override Task CleanupAsync()
    {
        if (_host != null)
        {
            _host.ConfigValueChanged -= OnConfigChanged;
            _host.LanguageChanged -= OnLanguageChanged;
        }
        return base.CleanupAsync();
    }
}

/// <summary>
/// 开机自启动 —— 跨平台实现：
/// Windows 注册表 HKCU\...\Run / macOS ~/Library/LaunchAgents plist / Linux ~/.config/autostart
/// </summary>
internal static class AutoStartHelper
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
