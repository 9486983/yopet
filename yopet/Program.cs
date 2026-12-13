using Avalonia;
using System;
using System.IO;
using yopet.UI;

namespace yopet;

class Program
{
    private static readonly string CrashLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".petdex", "crash.log");

    /// <summary>
    /// 进程启动时刻（用于记录冷启动到首窗口的耗时）。
    /// 必须放在显式静态构造函数里：没有它类型是 beforefieldinit，
    /// 字段初始化会被推迟到「首次访问」那一刻，测出来永远是 0 ms。
    /// </summary>
    public static readonly long StartTimestamp;

    static Program()
    {
        StartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    [STAThread]
    public static void Main(string[] args)
    {
        // 全局异常捕获
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                File.WriteAllText(CrashLogPath,
                    $"[{DateTime.Now:O}] UnhandledException\n{e.ExceptionObject}");
            }
            catch { }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try
            {
                File.WriteAllText(CrashLogPath,
                    $"[{DateTime.Now:O}] TaskException\n{e.Exception}");
            }
            catch { }
            e.SetObserved();
        };

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(CrashLogPath, $"[{DateTime.Now:O}] Main catch\n{ex}"); }
            catch { }
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .UseYopetArc()
            .LogToTrace();
}
