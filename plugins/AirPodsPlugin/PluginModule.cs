using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace AirPodsPlugin;

/// <summary>
/// 插件在自己的可卸载 AssemblyLoadContext 里加载，默认不会去插件目录旁边找依赖。
/// 这里注册一个解析器，把 plugins/deps 下的程序集按需加载进来
/// （本插件用到的是 WinRT 投影：Microsoft.Windows.SDK.NET.dll / WinRT.Runtime.dll）。
/// </summary>
internal static class PluginModule
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        try
        {
            var assembly = typeof(PluginModule).Assembly;
            var context = AssemblyLoadContext.GetLoadContext(assembly);
            var baseDirectory = Path.GetDirectoryName(assembly.Location);
            if (context is null || string.IsNullOrEmpty(baseDirectory))
                return;

            var dependencyDirectory = Path.Combine(baseDirectory, "deps");
            context.Resolving += (loadContext, assemblyName) =>
            {
                if (string.IsNullOrWhiteSpace(assemblyName.Name))
                    return null;

                var candidate = Path.Combine(dependencyDirectory, assemblyName.Name + ".dll");
                return File.Exists(candidate)
                    ? loadContext.LoadFromAssemblyPath(candidate)
                    : null;
            };
        }
        catch
        {
            // 解析器注册失败时，退化成只用宿主能解析到的程序集
        }
    }
}
