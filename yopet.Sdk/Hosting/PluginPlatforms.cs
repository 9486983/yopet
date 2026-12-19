namespace yopet.Sdk;

/// <summary>插件支持的操作系统平台（Flags，可组合，如 Windows | Linux）。</summary>
[Flags]
public enum PluginPlatforms
{
    None = 0,
    Windows = 1 << 0,
    MacOS = 1 << 1,
    Linux = 1 << 2,
    All = Windows | MacOS | Linux,
}

/// <summary>插件平台兼容性判定 —— 宿主在加载插件前用当前运行平台校验插件声明。</summary>
public static class PluginPlatformsExtensions
{
    /// <summary>当前进程运行所在平台（未知平台返回 None）。</summary>
    public static PluginPlatforms Current { get; } = DetectCurrent();

    /// <summary>声明的平台集合是否包含指定运行平台。</summary>
    public static bool Supports(this PluginPlatforms declared, PluginPlatforms currentPlatform) =>
        currentPlatform != PluginPlatforms.None && (declared & currentPlatform) != 0;

    /// <summary>声明的平台集合是否支持当前运行平台。</summary>
    public static bool SupportsCurrent(this PluginPlatforms declared) =>
        declared.Supports(Current);

    /// <summary>平台名称展示文本（日志 / 未加载原因使用）。</summary>
    public static string ToDisplayString(this PluginPlatforms platforms)
    {
        if (platforms == PluginPlatforms.None) return "无";
        if (platforms == PluginPlatforms.All) return "Windows / macOS / Linux";

        var names = new List<string>(3);
        if ((platforms & PluginPlatforms.Windows) != 0) names.Add("Windows");
        if ((platforms & PluginPlatforms.MacOS) != 0) names.Add("macOS");
        if ((platforms & PluginPlatforms.Linux) != 0) names.Add("Linux");
        return string.Join(" / ", names);
    }

    private static PluginPlatforms DetectCurrent()
    {
        if (OperatingSystem.IsWindows()) return PluginPlatforms.Windows;
        if (OperatingSystem.IsMacOS()) return PluginPlatforms.MacOS;
        if (OperatingSystem.IsLinux()) return PluginPlatforms.Linux;
        return PluginPlatforms.None;
    }
}
