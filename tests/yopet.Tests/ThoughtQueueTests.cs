using System.Diagnostics;
using Xunit;
using yopet.Sdk;
using yopet.Services;

namespace yopet.Tests;

public class ThoughtQueueTests
{
    [Fact]
    public async Task Last_queued_thought_is_hidden_after_its_duration()
    {
        var host = new PluginHostImpl(null!, null!, null!, null!, null!, null!);
        var shown = 0;
        var hidden = 0;
        var hideSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        host.OnShowQueuedThought = (_, _) => Interlocked.Increment(ref shown);
        host.OnHideThought = () =>
        {
            Interlocked.Increment(ref hidden);
            hideSignal.TrySetResult(true);
        };

        host.EnqueueThought(new ThoughtMessage { Title = "Agent Hooks", Text = "last", DurationMs = 60 });

        var completed = await Task.WhenAny(hideSignal.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(hideSignal.Task, completed);
        Assert.Equal(1, shown);
        Assert.Equal(1, hidden);

        // 气泡隐藏后不会又被后续循环误隐藏成多次
        await Task.Delay(200);
        Assert.Equal(1, hidden);
    }

    [Fact]
    public async Task Queued_thoughts_each_show_and_then_hide_in_order()
    {
        var host = new PluginHostImpl(null!, null!, null!, null!, null!, null!);
        var events = new List<string>();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lockObj = new object();

        host.OnShowQueuedThought = (_, text) =>
        {
            lock (lockObj)
            {
                events.Add("show:" + text);
                if (events.Count(x => x.StartsWith("show:", StringComparison.Ordinal)) == 2) { /* wait hide */ }
            }
        };
        host.OnHideThought = () =>
        {
            lock (lockObj)
            {
                events.Add("hide");
                if (events.Count(x => x == "hide") == 2) done.TrySetResult(true);
            }
        };

        host.EnqueueThought(new ThoughtMessage { Text = "first", DurationMs = 40 });
        host.EnqueueThought(new ThoughtMessage { Text = "second", DurationMs = 40 });

        var completed = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(done.Task, completed);
        Assert.Equal(new[] { "show:first", "hide", "show:second", "hide" }, events);
    }
}
