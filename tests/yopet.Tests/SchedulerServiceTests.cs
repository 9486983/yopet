using System.Collections.Concurrent;
using yopet.Services;
using Xunit;

namespace yopet.Tests;

public class SchedulerServiceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        Assert.Fail("等待超时");
    }

    [Fact]
    public async Task Interval_job_runs_immediately_and_repeats()
    {
        using var scheduler = new SchedulerService();
        var count = 0;

        scheduler.AddIntervalJob("t.interval", TimeSpan.FromMilliseconds(50), () =>
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        });
        scheduler.Start();

        await WaitUntilAsync(() => Volatile.Read(ref count) >= 3);
    }

    [Fact]
    public async Task Interval_job_without_immediate_run_waits_one_interval()
    {
        using var scheduler = new SchedulerService();
        var count = 0;

        scheduler.AddIntervalJob("t.delayed", TimeSpan.FromMilliseconds(300), () =>
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        }, runImmediately: false);
        scheduler.Start();

        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(0, Volatile.Read(ref count));

        await WaitUntilAsync(() => Volatile.Read(ref count) >= 1);
    }

    [Fact]
    public async Task Delay_job_runs_once_and_is_removed()
    {
        using var scheduler = new SchedulerService();
        var count = 0;

        scheduler.AddDelayJob("t.once", TimeSpan.FromMilliseconds(30), () =>
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        });
        scheduler.Start();

        await WaitUntilAsync(() => Volatile.Read(ref count) == 1);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Equal(1, Volatile.Read(ref count));
        Assert.DoesNotContain(scheduler.GetJobs(), job => job.JobId == "t.once");
    }

    [Fact]
    public async Task Pause_stops_execution_and_resume_restarts_it()
    {
        using var scheduler = new SchedulerService();
        var count = 0;

        scheduler.AddIntervalJob("t.pause", TimeSpan.FromMilliseconds(50), () =>
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        });
        scheduler.Start();

        await WaitUntilAsync(() => Volatile.Read(ref count) >= 1);

        scheduler.PauseJob("t.pause");
        await Task.Delay(100, TestContext.Current.CancellationToken);   // 让可能在途的一次跑完
        var afterPause = Volatile.Read(ref count);
        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.Equal(afterPause, Volatile.Read(ref count));

        scheduler.ResumeJob("t.pause");
        await WaitUntilAsync(() => Volatile.Read(ref count) > afterPause);
    }

    [Fact]
    public async Task Remove_job_stops_it()
    {
        using var scheduler = new SchedulerService();
        var count = 0;

        scheduler.AddIntervalJob("t.remove", TimeSpan.FromMilliseconds(30), () =>
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        });
        scheduler.Start();

        await WaitUntilAsync(() => Volatile.Read(ref count) >= 1);
        scheduler.RemoveJob("t.remove");

        await Task.Delay(100, TestContext.Current.CancellationToken);
        var snapshot = Volatile.Read(ref count);
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Equal(snapshot, Volatile.Read(ref count));
        Assert.DoesNotContain(scheduler.GetJobs(), job => job.JobId == "t.remove");
    }

    [Fact]
    public async Task Cron_job_fires_on_schedule()
    {
        using var scheduler = new SchedulerService();
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // 每秒一次（Quartz 6 字段），验证 cron 路径真的会跑起来
        scheduler.AddJob("t.cron", "* * * * * ?", () =>
        {
            fired.TrySetResult();
            return Task.CompletedTask;
        });
        scheduler.Start();

        var completed = await Task.WhenAny(fired.Task, Task.Delay(Timeout, TestContext.Current.CancellationToken));
        Assert.Same(fired.Task, completed);
    }

    [Fact]
    public async Task Same_job_id_is_replaced()
    {
        using var scheduler = new SchedulerService();
        var first = 0;
        var second = 0;

        scheduler.AddIntervalJob("t.replace", TimeSpan.FromMilliseconds(30), () =>
        {
            Interlocked.Increment(ref first);
            return Task.CompletedTask;
        });
        scheduler.AddIntervalJob("t.replace", TimeSpan.FromMilliseconds(30), () =>
        {
            Interlocked.Increment(ref second);
            return Task.CompletedTask;
        });
        scheduler.Start();

        await WaitUntilAsync(() => Volatile.Read(ref second) >= 2);
        Assert.Equal(0, Volatile.Read(ref first));
    }

    [Fact]
    public async Task Failing_job_does_not_stop_other_jobs()
    {
        using var scheduler = new SchedulerService();
        var ok = 0;

        scheduler.AddIntervalJob("t.boom", TimeSpan.FromMilliseconds(20),
            () => throw new InvalidOperationException("boom"));
        scheduler.AddIntervalJob("t.ok", TimeSpan.FromMilliseconds(20), () =>
        {
            Interlocked.Increment(ref ok);
            return Task.CompletedTask;
        });
        scheduler.Start();

        await WaitUntilAsync(() => Volatile.Read(ref ok) >= 3);
    }

    [Fact]
    public void Invalid_cron_throws_at_registration()
    {
        using var scheduler = new SchedulerService();
        Assert.Throws<FormatException>(() =>
            scheduler.AddJob("t.bad", "not a cron", () => Task.CompletedTask));
    }

    [Fact]
    public void Stop_is_idempotent_and_safe_before_start()
    {
        using var scheduler = new SchedulerService();
        scheduler.Stop();
        scheduler.Start();
        scheduler.Start();
        scheduler.Stop();
        scheduler.Stop();
    }
}
