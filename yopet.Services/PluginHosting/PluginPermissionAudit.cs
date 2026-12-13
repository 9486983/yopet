using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 插件权限的**静态核验** —— 读插件 dll 的元数据，看它到底引用了哪些外部能力，
/// 再和 <c>[Plugin(Permissions = ...)]</c> 的声明比对。
///
/// 这不是沙箱（插件仍在进程内，拦不住运行时的调用），但把「声明」变成「可核验的声明」：
///   - 声明了 Process 却压根没引用 → 声明过度（提示精简）；
///   - 没声明 Process 却引用了 `System.Diagnostics.Process` → **未声明就使用**，加载时告警。
///
/// 实现只看元数据（TypeRef / AssemblyRef），不执行插件代码、不加载类型，代价是一次 dll 读。
/// </summary>
public static class PluginPermissionAudit
{
    /// <summary>扫描 dll 引用到的外部能力。</summary>
    public static PluginPermissions Detect(string dllPath)
    {
        try
        {
            using var stream = File.OpenRead(dllPath);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata) return PluginPermissions.None;

            var reader = peReader.GetMetadataReader();
            var detected = PluginPermissions.None;

            foreach (var handle in reader.TypeReferences)
            {
                var typeRef = reader.GetTypeReference(handle);
                var ns = reader.GetString(typeRef.Namespace);
                var name = reader.GetString(typeRef.Name);

                if (ns is "System.Diagnostics" && name is "Process" or "ProcessStartInfo")
                    detected |= PluginPermissions.Process;

                if (ns is "System.IO" && name is "File" or "Directory" or "FileStream" or "StreamWriter" or "StreamReader")
                    detected |= PluginPermissions.Filesystem;

                if (ns is "System.Net.Http" or "System.Net.Sockets")
                    detected |= PluginPermissions.Network;

                if (ns is "System.Windows.Forms" && name is "Clipboard")
                    detected |= PluginPermissions.Clipboard;

                // Avalonia 的剪贴板接口
                if (ns is "Avalonia.Input.Platform" && name is "IClipboard")
                    detected |= PluginPermissions.Clipboard;
            }

            foreach (var handle in reader.AssemblyReferences)
            {
                var name = reader.GetString(reader.GetAssemblyReference(handle).Name);
                if (name is "System.Net.Http")
                    detected |= PluginPermissions.Network;
            }

            return detected;
        }
        catch
        {
            // 读不了元数据就不做判断，避免因为审计本身影响插件加载
            return PluginPermissions.None;
        }
    }

    /// <summary>
    /// 返回「检测到但未声明」的权限；全部声明到位时返回 <see cref="PluginPermissions.None"/>。
    /// </summary>
    public static PluginPermissions FindUndeclared(PluginPermissions declared, PluginPermissions detected) =>
        detected & ~declared;

    /// <summary>声明了却没用到的权限（提示精简声明用）。</summary>
    public static PluginPermissions FindOverDeclared(PluginPermissions declared, PluginPermissions detected) =>
        declared & ~detected;

    /// <summary>把权限位转成可读文本（None 为空串）。</summary>
    public static string ToText(PluginPermissions permissions) =>
        permissions == PluginPermissions.None ? "" : permissions.ToString();
}
