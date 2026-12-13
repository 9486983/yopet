namespace yopet.Core.Models;

/// <summary>插件展示与健康信息</summary>
public class PluginInfo
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>程序集加载 + 实例构造耗时（毫秒）</summary>
    public double LoadMs { get; set; }

    /// <summary><c>InitializeAsync</c> 耗时（毫秒）</summary>
    public double InitMs { get; set; }

    /// <summary>初始化失败原因（成功为 null）</summary>
    public string? Error { get; set; }

    /// <summary>是否初始化成功</summary>
    public bool IsHealthy => Error is null;

    /// <summary>插件声明的权限位（由 <c>[Plugin(...)]</c> 声明）</summary>
    public int Permissions { get; set; }

    /// <summary>权限的人类可读形式，例如 "Filesystem, Network"；None 时为空串</summary>
    public string PermissionsText { get; set; } = "";

    /// <summary>用了但没声明的权限（None 表示声明完整）</summary>
    public int UndeclaredPermissions { get; set; }

    /// <summary>未声明权限的可读文本（用于列表里的 ⚠ 提示）</summary>
    public string UndeclaredPermissionsText { get; set; } = "";
}
