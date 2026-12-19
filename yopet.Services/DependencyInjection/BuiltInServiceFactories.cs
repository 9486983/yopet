using yopet.Sdk;
using yopet.Services.Localization;
using yopet.Services.Logging;

namespace yopet.Services.DependencyInjection;

/// <summary>需要外部路径/特殊构造的内置服务工厂 —— 由扫描器自动注册。</summary>
internal static class BuiltInServiceFactories
{
    /// <summary>
    /// 宿主默认日志：写到用户数据目录（安装目录如 Program Files 通常不可写，
    /// 之前写 plugins/logs 会导致装到 Program Files 后日志静默失效）。
    /// </summary>
    [AutoRegisterFactory(typeof(IPluginLogger))]
    public static IPluginLogger CreateHostLogger() => new PluginLogger(
        new LoggerService(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "yopet", "logs")),
        "Host");

    [AutoRegisterFactory(typeof(ILocalizer))]
    public static ILocalizer CreateLocalizer() => new Localizer();
}
