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

        await hideSignal.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(shown >= 1);
        Assert.True(hidden >= 1);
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

        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "show:first", "hide", "show:second", "hide" }, events);
    }
}
