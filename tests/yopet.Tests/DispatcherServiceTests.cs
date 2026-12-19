using Xunit;
using yopet.Core.Interfaces;
using yopet.Sdk;

namespace yopet.Tests;

/// <summary>
/// UI 线程调度服务（IDispatcherService）的回归测试：
/// 插件统一走 Dispatcher.Post / InvokeAsync，不再直接拼 Avalonia 长路径。
/// </summary>
public class DispatcherServiceTests
{
    [Fact]
    public async Task Null_dispatcher_runs_delegates_inline_so_awaits_never_hang()
    {
        IDispatcherService dispatcher = NullDispatcherService.Instance;

        Assert.True(dispatcher.CheckAccess());

        var posted = 0;
        dispatcher.Post(() => posted++);

        var value = await dispatcher.InvokeAsync(() => 42);
        Assert.Equal(42, value);

        var ran = false;
        await dispatcher.InvokeAsync(() => { ran = true; });
        Assert.True(ran);

        var asyncValue = await dispatcher.InvokeAsync(async () =>
        {
            await Task.Yield();
            return "ok";
        });
        Assert.Equal("ok", asyncValue);
    }

    [Fact]
    public async Task Null_dispatcher_await_async_action_waits_for_inner_task()
    {
        IDispatcherService dispatcher = NullDispatcherService.Instance;
        var finished = false;

        await dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            finished = true;
        });

        Assert.True(finished);
    }
}
