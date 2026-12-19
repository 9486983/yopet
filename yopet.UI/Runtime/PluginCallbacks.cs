namespace yopet.UI;

/// <summary>
/// 插件回调的统一异常边界。
///
/// 插件的动作/菜单回调是外部代码：抛异常时如果直接从 <c>async void</c> 事件处理器里逃出去，
/// 会变成未处理异常（Avalonia 默认会终止进程）——一个写坏的插件就能把宠物带走。
/// 所有调用点都经过这里，失败只记录、不影响宿主。
/// </summary>
public static class PluginCallbacks
{
    /// <summary>由 App 接到宿主日志器上。</summary>
    public static Action<string, Exception>? OnError { get; set; }

    /// <summary>等待回调完成，异常由此吞掉并上报。</summary>
    public static async Task RunAsync(Func<Task>? callback, string name)
    {
        if (callback is null) return;

        try
        {
            await callback();
        }
        catch (OperationCanceledException)
        {
            // 插件取消自己的任务属于正常流程
        }
        catch (Exception ex)
        {
            Report(name, ex);
        }
    }

    /// <summary>不等待：用于 UI 事件里触发的长任务。</summary>
    public static void Fire(Func<Task>? callback, string name)
    {
        if (callback is null) return;
        _ = RunAsync(callback, name);
    }

    /// <summary>同步回调（如无返回值的菜单项）也要有边界。</summary>
    public static void Run(Action? callback, string name)
    {
        if (callback is null) return;

        try
        {
            callback();
        }
        catch (Exception ex)
        {
            Report(name, ex);
        }
    }

    private static void Report(string name, Exception ex)
    {
        System.Diagnostics.Debug.WriteLine($"[PluginCallback] {name}: {ex}");
        try { OnError?.Invoke(name, ex); } catch { /* 日志自身失败不能再抛 */ }
    }
}
