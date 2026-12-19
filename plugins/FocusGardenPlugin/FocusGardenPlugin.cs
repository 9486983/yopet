using System.Globalization;
using yopet.Core.Models;
using yopet.Sdk;

namespace FocusGardenPlugin;

/// <summary>
/// 桌宠专注花园 —— 让宠物陪你完成一次专注，结束后花园里长出一棵树。
/// 展示 SDK 的动画轮换（RunWithAnimation）、气泡、反应 emoji、配置读写与菜单动作。
/// </summary>
[Plugin("专注花园", Version = "1.0.0",
    Description = "让桌宠陪你专注：每完成一次专注，花园里就长出一棵树",
    SupportedPlatforms = PluginPlatforms.All,
    Permissions = PluginPermissions.Ui)]
public sealed class FocusGardenPlugin : PluginBase
{
    private const string MinutesKey = "fg_minutes";
    private const string TreesKey = "fg_trees";
    private const string TodayTreesKey = "fg_today_trees";
    private const string TodayKey = "fg_today";
    private const string TotalMinutesKey = "fg_total_minutes";

    private IPluginHost? _host;
    private int _focusing;

    public FocusGardenPlugin(PluginContext context)
        : base(context)
    {
    }

    public override string Name => T("Name");

    public override async Task InitializeAsync(IPluginHost host)
    {
        _host = host;
        await base.InitializeAsync(host);

        host.RegisterConfig(new PluginConfigSection
        {
            Key = "focus_garden",
            Title = T("Name"),
            Emoji = "🌱",
            Fields = new()
            {
                new()
                {
                    Key = MinutesKey,
                    Label = T("MinutesLabel"),
                    Type = PluginConfigFieldType.Number,
                    DefaultValue = "25",
                    MinValue = 5,
                    MaxValue = 90,
                    Description = T("MinutesDesc"),
                },
            },
        }, Name);

        host.RegisterAction(new PluginAction
        {
            Name = T("ActionName"),
            Emoji = "🌱",
            Description = T("ActionDesc"),
            Group = T("Group"),
            Target = ActionTarget.ContextMenu,
            Display = LocalizedDisplay.Of(
                name: () => T("ActionName"),
                description: () => T("ActionDesc")),
            Callback = () => StartFocusAsync(host),
        });

        host.RegisterAction(new PluginAction
        {
            Name = T("GardenActionName"),
            Emoji = "🌳",
            Description = T("GardenActionDesc"),
            Group = T("Group"),
            Target = ActionTarget.ContextMenu,
            Display = LocalizedDisplay.Of(
                name: () => T("GardenActionName"),
                description: () => T("GardenActionDesc")),
            Callback = () => { ShowGarden(host); return Task.CompletedTask; },
        });

        host.LanguageChanged += OnLanguageChanged;
        Logger.Info("专注花园插件已加载");
    }

    private void OnLanguageChanged(object? sender, string cultureName)
    {
        // 菜单显示走 LocalizedDisplay 动态取值；配置页标题刷新由宿主统一设置页处理
    }

    private static int ReadMinutes(IPluginHost host) =>
        int.TryParse(host.GetConfig(MinutesKey), out var minutes)
            ? Math.Clamp(minutes, 5, 90)
            : 25;

    private static int ReadInt(IPluginHost host, string key) =>
        int.TryParse(host.GetConfig(key), out var value) ? Math.Max(0, value) : 0;

    private static string TodayStamp => DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static int ReadTodayTrees(IPluginHost host) =>
        string.Equals(host.GetConfig(TodayKey), TodayStamp, StringComparison.Ordinal)
            ? ReadInt(host, TodayTreesKey)
            : 0;

    private async Task StartFocusAsync(IPluginHost host)
    {
        if (Interlocked.CompareExchange(ref _focusing, 1, 0) == 1)
        {
            host.ShowThought(T("BusyTitle"), T("BusyMsg"));
            return;
        }

        var minutes = ReadMinutes(host);
        try
        {
            host.ShowThought(T("StartTitle"), string.Format(T("StartMsg"), minutes));

            await host.RunWithAnimation(
                new[] { PetAnimation.Waiting, PetAnimation.Review },
                ct => Task.Delay(TimeSpan.FromMinutes(minutes), ct));

            var trees = RecordTree(host, minutes);
            host.ShowReaction("🎉", PetAnimation.Jump);
            host.ShowThought(T("DoneTitle"), string.Format(T("DoneMsg"), trees));

            if (trees > 0 && trees % 10 == 0)
                host.ShowThought(T("MilestoneTitle"), string.Format(T("MilestoneMsg"), trees));
        }
        catch (OperationCanceledException)
        {
            host.ShowThought(T("CancelledTitle"), T("CancelledMsg"));
        }
        finally
        {
            Interlocked.Exchange(ref _focusing, 0);
        }
    }

    private static int RecordTree(IPluginHost host, int minutes)
    {
        var today = TodayStamp;
        var todayTrees = ReadTodayTrees(host) + 1;
        var trees = ReadInt(host, TreesKey) + 1;
        var totalMinutes = ReadInt(host, TotalMinutesKey) + minutes;

        host.SaveConfigValues(new Dictionary<string, string?>
        {
            [TodayKey] = today,
            [TodayTreesKey] = todayTrees.ToString(CultureInfo.InvariantCulture),
            [TreesKey] = trees.ToString(CultureInfo.InvariantCulture),
            [TotalMinutesKey] = totalMinutes.ToString(CultureInfo.InvariantCulture),
        });

        return trees;
    }

    private void ShowGarden(IPluginHost host)
    {
        var trees = ReadInt(host, TreesKey);
        if (trees == 0)
        {
            host.ShowThought(T("GardenTitle"), T("GardenEmpty"));
            host.ShowReaction("🌱", PetAnimation.Wave);
            return;
        }

        var todayTrees = ReadTodayTrees(host);
        var totalMinutes = ReadInt(host, TotalMinutesKey);
        host.ShowThought(T("GardenTitle"), string.Format(T("GardenStats"), trees, todayTrees, totalMinutes));
        host.ShowReaction("🌳", PetAnimation.Wave);
    }

    public override Task CleanupAsync()
    {
        if (_host != null)
            _host.LanguageChanged -= OnLanguageChanged;
        _host = null;
        return base.CleanupAsync();
    }
}
