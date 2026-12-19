using yopet.Core.Interfaces;

namespace yopet.Sdk;

/// <summary>无操作 UI 调度实现，用于未使用依赖注入的旧插件回退。</summary>
public sealed class NullDispatcherService : IDispatcherService
{
    public static readonly NullDispatcherService Instance = new();

    private NullDispatcherService()
    {
    }

    /// <summary>没有 UI 线程的概念，视为永远在「UI 线程」。</summary>
    public bool CheckAccess() => true;

    public void Post(Action action)
    {
    }

    /// <summary>无 UI 线程可切，直接在当前线程执行，避免等待一个永远不会完成的任务。</summary>
    public Task InvokeAsync(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());

    public Task InvokeAsync(Func<Task> action) => action();

    public Task<T> InvokeAsync<T>(Func<Task<T>> func) => func();
}
