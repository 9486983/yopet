using System.Diagnostics;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Avalonia.Media;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.UI.Views;
using SettingPlugin.Core;

namespace SettingPlugin;

[Plugin("设置", Version = "1.0.0",
    Description = "开机自启、动画速度、字体、主题与插件列表管理",
    SupportedPlatforms = PluginPlatforms.All,
    Permissions = PluginPermissions.Filesystem | PluginPermissions.Process | PluginPermissions.Ui)]
public class SettingPlugin : PluginBase
{
    public SettingPlugin(PluginContext context) : base(context)
    {
    }

    private const string KeyAutoStart = "st_auto_start";
    private const string KeyAnimSpeed = "st_anim_speed";
    private const string KeyTheme = "st_theme";
    private const string KeyPermissionPolicy = "st_permission_policy";
    private const string KeyLanguage = "st_language";
    private const string KeyFontFamily = "st_font_family";

    private static readonly JsonSerializerOptions McpJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private IPluginHost? _host;
    private PluginConfigSection? _section;

    public override string Name => T("Name");

    public override string Description => T("Description");

    public override async Task InitializeAsync(IPluginHost host)
    {
        _host = host;
        await base.InitializeAsync(host);

        // 字体枚举走平台字体服务，需要在 UI 线程执行；热重载时插件在后台线程初始化，这里切回 UI 线程取列表
        var fontOptions = await InvokeAsync(() => BuildFontOptions(host.GetFontFamily()));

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
                    DefaultValue = AutoStartService.IsEnabled() ? "true" : "false",
                    Description = T("AutoStartDesc"),
                },
                new()
                {
                    Key = KeyFontFamily,
                    Label = T("FontFamilyLabel"),
                    Type = PluginConfigFieldType.Dropdown,
                    DefaultValue = host.GetFontFamily(),
                    Options = fontOptions,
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
            host.SetConfig(KeyAutoStart, AutoStartService.IsEnabled() ? "true" : "false");
        if (host.GetConfig(KeyAnimSpeed) == null)
            host.SetConfig(KeyAnimSpeed, host.GetAnimationSpeedMs().ToString("0"));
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
                    AutoStartService.Enable();
                else
                    AutoStartService.Disable();
                break;

            case KeyAnimSpeed:
                if (double.TryParse(host.GetConfig(KeyAnimSpeed), out var ms))
                    host.SetAnimationSpeedMs(ms);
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

    // ──────────────────────────────────────────────
    //  Agent / MCP 可调用动作（[McpAction] 声明式暴露）
    // ──────────────────────────────────────────────

    [McpAction("get_settings",
        Name = "读取应用设置",
        Description = "读取 yopet 当前应用设置（主题、语言、字体、动画速度、开机自启、插件权限策略，JSON）。不需要参数。",
        Emoji = "⚙️")]
    public Task<string> GetSettingsAsync()
    {
        var host = RequireHost();
        return InvokeAsync(() => SerializeSettings(host));
    }

    [McpAction("set_setting",
        Name = "修改应用设置",
        Description = "修改 yopet 应用设置并立即生效（同时持久化）。key 支持：theme（light/dark）、language（zh-CN/en-US）、font_family（传空字符串恢复默认）、animation_speed_ms（30-300）、auto_start（true/false）。",
        Emoji = "⚙️")]
    public Task<string> SetSettingAsync(
        [McpParameter("设置项：theme / language / font_family / animation_speed_ms / auto_start")] string key,
        [McpParameter("新的值，例如 dark、en-US、Microsoft YaHei、80、true；font_family 传空字符串恢复默认")] string value)
    {
        var host = RequireHost();
        return InvokeAsync(() =>
        {
            var normalizedKey = (key ?? "").Trim().ToLowerInvariant();
            var rawValue = (value ?? "").Trim();

            var applied = normalizedKey switch
            {
                "theme" => ApplyTheme(host, rawValue),
                "language" => ApplyLanguage(host, rawValue),
                "font_family" => ApplyFontFamily(host, rawValue),
                "animation_speed_ms" => ApplyAnimationSpeed(host, rawValue),
                "auto_start" => ApplyAutoStart(host, rawValue),
                _ => throw new InvalidOperationException(
                    $"不支持的设置项 '{key}'；支持 theme / language / font_family / animation_speed_ms / auto_start"),
            };

            return JsonSerializer.Serialize(new
            {
                ok = true,
                key = normalizedKey,
                value = applied,
                settings = CreateSettingsSnapshot(host),
            }, McpJsonOptions);
        });
    }

    private IPluginHost RequireHost() =>
        _host ?? throw new InvalidOperationException("设置插件尚未初始化");

    private static string SerializeSettings(IPluginHost host) =>
        JsonSerializer.Serialize(CreateSettingsSnapshot(host), McpJsonOptions);

    private static object CreateSettingsSnapshot(IPluginHost host) => new
    {
        theme = host.GetDarkTheme() ? "dark" : "light",
        darkTheme = host.GetDarkTheme(),
        language = host.GetLanguage(),
        fontFamily = host.GetFontFamily(),
        animationSpeedMs = host.GetAnimationSpeedMs(),
        autoStart = AutoStartService.IsEnabled(),
        permissionPolicy = host.GetConfig(KeyPermissionPolicy) ?? "Warn",
    };

    private static string ApplyTheme(IPluginHost host, string value)
    {
        var theme = value.ToLowerInvariant() switch
        {
            "light" or "浅色" => "light",
            "dark" or "深色" => "dark",
            _ => throw new InvalidOperationException("theme 仅支持 light 或 dark"),
        };
        host.SetConfig(KeyTheme, theme);
        host.SetDarkTheme(theme == "dark");
        return theme;
    }

    private static string ApplyLanguage(IPluginHost host, string value)
    {
        var language = value.ToLowerInvariant() switch
        {
            "zh" or "zh-cn" or "简体中文" => "zh-CN",
            "en" or "en-us" or "english" => "en-US",
            _ => throw new InvalidOperationException("language 仅支持 zh-CN 或 en-US"),
        };
        host.SetConfig(KeyLanguage, language);
        host.SetLanguage(language);
        return language;
    }

    private string ApplyFontFamily(IPluginHost host, string value)
    {
        host.SetConfig(KeyFontFamily, value);
        host.SetFontFamily(value);
        RefreshSectionLabels();
        return value;
    }

    private static string ApplyAnimationSpeed(IPluginHost host, string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ms)
            || double.IsNaN(ms) || double.IsInfinity(ms) || ms < 30 || ms > 300)
        {
            throw new InvalidOperationException("animation_speed_ms 必须是 30 到 300 之间的数字");
        }

        var normalized = ms.ToString("0.##", CultureInfo.InvariantCulture);
        host.SetConfig(KeyAnimSpeed, normalized);
        host.SetAnimationSpeedMs(ms);
        return normalized;
    }

    private static string ApplyAutoStart(IPluginHost host, string value)
    {
        var enabled = value.Trim().ToLowerInvariant() switch
        {
            "true" or "1" or "yes" or "on" => true,
            "false" or "0" or "no" or "off" => false,
            _ => throw new InvalidOperationException("auto_start 仅支持 true 或 false"),
        };
        if (enabled) AutoStartService.Enable();
        else AutoStartService.Disable();

        var normalized = enabled ? "true" : "false";
        host.SetConfig(KeyAutoStart, normalized);
        return normalized;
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
