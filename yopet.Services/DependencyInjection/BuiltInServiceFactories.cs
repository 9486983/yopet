using yopet.Sdk;
using yopet.Services.Configuration;
using yopet.Services.Localization;
using yopet.Services.Logging;

namespace yopet.Services.DependencyInjection;

/// <summary>需要外部路径/特殊构造的内置服务工厂 —— 由扫描器自动注册。</summary>
internal static class BuiltInServiceFactories
{
    /// <summary>
    /// 宿主默认日志：写到安装目录的 plugins/logs；安装目录不可写（如装在 Program Files）时
    /// 由 <see cref="LoggerService"/> 自动回退到临时目录，不会静默丢日志。
    /// </summary>
    [AutoRegisterFactory(typeof(IPluginLogger))]
    public static IPluginLogger CreateHostLogger() => new PluginLogger(
        new LoggerService(AppPaths.LogsDirectory),
        "Host");

    [AutoRegisterFactory(typeof(ILocalizer))]
    public static ILocalizer CreateLocalizer() => new Localizer();
}
