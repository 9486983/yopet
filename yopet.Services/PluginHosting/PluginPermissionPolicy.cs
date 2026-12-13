using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 插件权限策略：声明与实际引用不符时怎么处理。
///
/// 说明：插件与宿主同进程，运行时调不出沙箱；这里是**加载期**的准入闸门 ——
/// 静态扫出「声明之外还引用了进程/文件/网络」就直接不加载。
/// </summary>
public enum PluginPermissionPolicy
{
    /// <summary>不做核验（快，但不看声明）。</summary>
    Off = 0,

    /// <summary>核验并告警，仍然加载（默认）。</summary>
    Warn = 1,

    /// <summary>核验，未声明的插件拒绝加载。</summary>
    Block = 2,
}

public static class PluginPermissionPolicyExtensions
{
    /// <summary>解析配置里的字符串；无法识别时退回 <see cref="PluginPermissionPolicy.Warn"/>。</summary>
    public static PluginPermissionPolicy Parse(string? value) =>
        Enum.TryParse<PluginPermissionPolicy>(value, ignoreCase: true, out var policy)
            ? policy
            : PluginPermissionPolicy.Warn;

    /// <summary>该插件在这一策略下是否应被拒绝加载。</summary>
    public static bool ShouldReject(this PluginPermissionPolicy policy, PluginPermissions undeclared) =>
        policy == PluginPermissionPolicy.Block && undeclared != PluginPermissions.None;
}
