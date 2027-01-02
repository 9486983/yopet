using Xunit;
using yopet.Sdk;

namespace yopet.Tests;

public class PluginEventPoolTests
{
    [Fact]
    public void Click_background_script_and_foreground_bubble_do_not_conflict()
    {
        var pool = new PluginEventPool();
        var changed = 0;
        pool.ConflictsChanged += (_, _) => changed++;

        pool.Register("Automation", EventNames.PetClicked, new Action(() => { }),
            EventChannelCatalog.BackgroundAction);
        pool.Register("SystemUsage", EventNames.PetClicked, new Action(() => { }),
            EventChannelCatalog.UiBubble);

        Assert.Empty(pool.GetConflicts());
        Assert.Equal(0, changed);
    }

    [Fact]
    public void Additive_channel_allows_multiple_plugins_without_conflict()
    {
        var pool = new PluginEventPool();

        pool.Register("Automation", EventNames.PetClicked, new Action(() => { }),
            EventChannelCatalog.BackgroundAction);
        pool.Register("ScriptRunner", EventNames.PetClicked, new Action(() => { }),
            EventChannelCatalog.BackgroundAction);

        Assert.Empty(pool.GetConflicts());
    }

    [Fact]
    public void Two_plugins_on_same_exclusive_channel_report_and_clear_conflict()
    {
        var pool = new PluginEventPool();
        var snapshots = new List<IReadOnlyList<PluginEventConflict>>();
        pool.ConflictsChanged += (_, args) => snapshots.Add(args.Conflicts);

        pool.Register("MonitorA", EventNames.PetClicked, new Action(() => { }),
            EventChannelCatalog.UiBubble);
        pool.Register("MonitorB", EventNames.PetClicked, new Action(() => { }),
            EventChannelCatalog.UiBubble);

        var conflict = Assert.Single(pool.GetConflicts());
        Assert.Equal(EventNames.PetClicked, conflict.EventName);
        Assert.Equal(EventChannelCatalog.UiBubble, conflict.Channel);
        Assert.Equal(new[] { "MonitorA", "MonitorB" }, conflict.PluginNames);
        Assert.Single(snapshots);

        pool.Unregister("MonitorB", EventNames.PetClicked);

        Assert.Empty(pool.GetConflicts());
        Assert.Equal(2, snapshots.Count);
        Assert.Empty(snapshots[1]);
    }

    [Fact]
    public void Switching_channel_recomputes_conflicts_immediately()
    {
        var pool = new PluginEventPool();
        pool.Register("MonitorA", EventNames.PetClicked, new Action(() => { }),
            EventChannelCatalog.UiBubble);
        pool.Register("MonitorB", EventNames.PetClicked, new Action(() => { }),
            EventChannelCatalog.UiBubble);
        Assert.Single(pool.GetConflicts());

        // 同一插件重新注册并改到可叠加通道：冲突应立刻消失
        pool.Register("MonitorB", EventNames.PetClicked, new Action(() => { }),
            EventChannelCatalog.BackgroundAction);

        Assert.Empty(pool.GetConflicts());
    }

    [Fact]
    public void Same_plugin_reregister_replaces_handler_without_user_conflict()
    {
        var pool = new PluginEventPool();
        var changed = 0;
        pool.ConflictsChanged += (_, _) => changed++;

        var calls = 0;
        pool.Register("MonitorA", EventNames.PetClicked, new Action(() => calls++),
            EventChannelCatalog.UiBubble);
        pool.Register("MonitorA", EventNames.PetClicked, new Action(() => calls += 10),
            EventChannelCatalog.UiBubble);

        Assert.Empty(pool.GetConflicts());
        Assert.Equal(0, changed);
        pool.Publish(EventNames.PetClicked);
        Assert.Equal(10, calls);
    }

    [Fact]
    public void Missing_channel_falls_back_to_conservative_generic_conflict()
    {
        var pool = new PluginEventPool();
        pool.Register("PluginA", EventNames.PetHoverEntered, new Action(() => { }));
        pool.Register("PluginB", EventNames.PetHoverEntered, new Action(() => { }));

        var conflict = Assert.Single(pool.GetConflicts());
        Assert.Equal(EventChannelCatalog.Generic, conflict.Channel);
        Assert.Equal(EventChannelPolicy.Exclusive, EventChannelCatalog.Resolve(conflict.Channel).Policy);
    }

    [Fact]
    public void Claim_handler_takes_over_and_skips_regular_subscribers()
    {
        var pool = new PluginEventPool();
        var regular = 0;
        pool.Register("SystemUsage", EventNames.PetClicked, new Action(() => regular++),
            EventChannelCatalog.UiBubble);
        pool.RegisterClaim("AirPods", EventNames.PetClicked, () => true);

        pool.Publish(EventNames.PetClicked);

        Assert.Equal(0, regular);
    }

    [Fact]
    public void Claim_handler_that_declines_falls_back_to_regular_subscribers()
    {
        var pool = new PluginEventPool();
        var regular = 0;
        pool.Register("SystemUsage", EventNames.PetClicked, new Action(() => regular++),
            EventChannelCatalog.UiBubble);
        pool.RegisterClaim("AirPods", EventNames.PetClicked, () => false);

        pool.Publish(EventNames.PetClicked);

        Assert.Equal(1, regular);
    }

    [Fact]
    public void Claim_handler_exception_counts_as_not_claimed()
    {
        var pool = new PluginEventPool();
        var regular = 0;
        pool.RegisterClaim("Broken", EventNames.PetClicked, () => throw new InvalidOperationException());
        pool.Register("SystemUsage", EventNames.PetClicked, new Action(() => regular++),
            EventChannelCatalog.UiBubble);

        pool.Publish(EventNames.PetClicked);

        Assert.Equal(1, regular);
    }

    [Fact]
    public void Claim_handler_does_not_report_exclusive_channel_conflict()
    {
        var pool = new PluginEventPool();
        pool.RegisterClaim("AirPods", EventNames.PetClicked, () => true);
        pool.Register("SystemUsage", EventNames.PetClicked, new Action(() => { }),
            EventChannelCatalog.UiBubble);

        Assert.Empty(pool.GetConflicts());
    }

    [Fact]
    public void Unregister_removes_claim_handler()
    {
        var pool = new PluginEventPool();
        var regular = 0;
        pool.RegisterClaim("AirPods", EventNames.PetClicked, () => true);
        pool.Register("SystemUsage", EventNames.PetClicked, new Action(() => regular++),
            EventChannelCatalog.UiBubble);

        pool.Unregister("AirPods", EventNames.PetClicked);
        pool.Publish(EventNames.PetClicked);

        Assert.Equal(1, regular);
    }
}
