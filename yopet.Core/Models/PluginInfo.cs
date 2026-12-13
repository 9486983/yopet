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
}
