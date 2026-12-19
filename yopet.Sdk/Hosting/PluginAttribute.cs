namespace yopet.Sdk;

/// <summary>插件元数据特性</summary>
[AttributeUsage(AttributeTargets.Class)]
public class PluginAttribute : Attribute
{
    public string Name { get; }
    public string Version { get; set; } = "1.0.0";
    public string Description { get; set; } = "";

    /// <summary>
    /// 插件会用到宿主之外的资源。宿主在加载时写日志、在插件列表里展示，
    /// 让「这个插件能干什么」对用户可见（不是沙箱，见 <see cref="PluginPermissions"/>）。
    /// </summary>
    public PluginPermissions Permissions { get; set; } = PluginPermissions.None;

    /// <summary>
    /// 插件支持的操作系统平台。宿主启动加载前会与当前运行平台比对，不匹配则不载入。
    /// 默认 <see cref="PluginPlatforms.All"/> 兼容未声明的旧插件；新插件请结合业务代码显式声明。
    /// </summary>
    public PluginPlatforms SupportedPlatforms { get; set; } = PluginPlatforms.All;

    public PluginAttribute(string name) => Name = name;
}
