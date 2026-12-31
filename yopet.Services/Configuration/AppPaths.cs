namespace yopet.Services.Configuration;

/// <summary>
/// 宿主统一路径表 —— 用户数据、配置、日志、启动指标、插件目录与崩溃日志的单一来源，
/// 避免各处重复拼路径；无 LocalApplicationData（部分 Linux/容器环境）时回退临时目录。
/// </summary>
public static class AppPaths
{
    public const string AppName = "yopet";

    public static string HomeDirectory { get; } =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string UserDataDirectory { get; } =
        Path.Combine(GetLocalAppDataDirectory(), AppName);

    public static string ConfigDirectory { get; } =
        Path.Combine(GetAppDataDirectory(), AppName);

    public static string ConfigFile { get; } =
        Path.Combine(ConfigDirectory, "config.json");

    /// <summary>
    /// 日志写在安装目录的 <c>plugins/logs</c>（和旧行为一致，方便直接翻）；
    /// 安装目录不可写时由 <see cref="Logging.LoggerService"/> 回退到临时目录。
    /// </summary>
    public static string LogsDirectory { get; } =
        Path.Combine(AppContext.BaseDirectory, "plugins", "logs");

    public static string StartupLogFile { get; } =
        Path.Combine(UserDataDirectory, "startup.log");

    public static string CrashLogFile { get; } =
        Path.Combine(HomeDirectory, ".petdex", "crash.log");

    public static string PluginDirectory => Path.Combine(AppContext.BaseDirectory, "plugins");

    private static string GetLocalAppDataDirectory()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(path) ? Path.GetTempPath() : path;
    }

    private static string GetAppDataDirectory()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return string.IsNullOrWhiteSpace(path) ? GetLocalAppDataDirectory() : path;
    }
}
