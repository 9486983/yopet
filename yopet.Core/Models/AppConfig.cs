namespace yopet.Core.Models;

/// <summary>应用配置</summary>
public class AppConfig
{
    /// <summary>插件权限策略：Off（不核验）/ Warn（告警仍加载，默认）/ Block（未声明即拒绝加载）。</summary>
    public string PluginPermissionPolicy { get; set; } = "Warn";

    /// <summary>当前配置结构版本（改动数据结构时 +1，并在 ConfigMigrations 里补一步迁移）</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>配置文件自身的结构版本；旧文件没有这个字段时按 0 处理</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public double WindowWidth { get; set; } = 420;
    public double WindowHeight { get; set; } = 768;
    public string PetName { get; set; } = "小宠";
    public string CurrentPetId { get; set; } = "petdex:kirby";
    public double PetWindowX { get; set; } = 1200;
    public double PetWindowY { get; set; } = 100;
    public bool IsDarkTheme { get; set; } = true;
    public bool EnableAutoStart { get; set; }
    public double AnimFrameDurationMs { get; set; } = 100.0;

    /// <summary>动效等级：full（完整）/ reduced（减弱：关掉弹跳、浮动等装饰动效）/ off（关闭：瞬时切换）。</summary>
    public string MotionLevel { get; set; } = "full";

    public string Language { get; set; } = "zh-CN";

    /// <summary>程序运行时字体家族；空字符串表示沿用默认字体（Inter / 系统回退）。</summary>
    public string FontFamily { get; set; } = "";

    /// <summary>插件自定义配置存储</summary>
    public Dictionary<string, string> PluginValues { get; set; } = new();

    /// <summary>已激活的默认拖放操作名称（持久化，重启恢复）</summary>
    public string? ActivatedFileActionName { get; set; }
}
