namespace yopet.Core.Interfaces;

/// <summary>
/// UI 线程调度服务 —— 抽象 Avalonia Dispatcher，供宿主与插件统一使用，
/// 业务代码不必再写 <c>Avalonia.Threading.Dispatcher.UIThread...</c> 长路径。
/// 用法与日志同级：<c>Logger.Info(...)</c> / <c>Dispatcher.Post(...)</c> / <c>await Dispatcher.InvokeAsync(...)</c>。
/// </summary>
public interface IDispatcherService
{
    /// <summary>当前线程是否就是 UI 线程。</summary>
    bool CheckAccess();

    /// <summary>投递到 UI 线程执行（不等待结果，异常由实现方吸收/上报）。</summary>
    void Post(Action action);

    /// <summary>在 UI 线程执行同步委托并等待完成。</summary>
    Task InvokeAsync(Action action);

    /// <summary>在 UI 线程执行同步委托并返回结果。</summary>
    Task<T> InvokeAsync<T>(Func<T> func);

    /// <summary>在 UI 线程执行异步委托并等待完成（内部的 await 会回到 UI 线程）。</summary>
    Task InvokeAsync(Func<Task> action);

    /// <summary>在 UI 线程执行异步委托并返回结果（内部的 await 会回到 UI 线程）。</summary>
    Task<T> InvokeAsync<T>(Func<Task<T>> func);
}
