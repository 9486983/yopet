using yopet.Services.DependencyInjection;
using Avalonia.Threading;
using yopet.Core.Interfaces;

namespace yopet.Services;

/// <summary>Avalonia 调度器实现 —— UI 线程调度的唯一入口，接口语义见 <see cref="IDispatcherService"/>。</summary>
[AutoRegister]
public class AvaloniaDispatcherService : IDispatcherService
{
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void Post(Action action) => Dispatcher.UIThread.Post(action);

    public async Task InvokeAsync(Action action) =>
        await Dispatcher.UIThread.InvokeAsync(action);

    public async Task<T> InvokeAsync<T>(Func<T> func) =>
        await Dispatcher.UIThread.InvokeAsync(func);

    public async Task InvokeAsync(Func<Task> action) =>
        await Dispatcher.UIThread.InvokeAsync(action);

    public async Task<T> InvokeAsync<T>(Func<Task<T>> func) =>
        await Dispatcher.UIThread.InvokeAsync(func);
}
