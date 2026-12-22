namespace yopet.Sdk;

/// <summary>事件效果通道的冲突策略。</summary>
public enum EventChannelPolicy
{
    /// <summary>可叠加：多个插件同时响应同一事件不会互相影响（例如后台任务）。</summary>
    Additive,

    /// <summary>独占：同一事件只应有一个插件占用该效果资源（例如宠物气泡展示）。</summary>
    Exclusive,
}

/// <summary>效果通道定义：描述插件响应事件时实际占用的资源/表现。</summary>
public sealed record EventChannelDefinition(string Key, EventChannelPolicy Policy, string DisplayKey);

/// <summary>
/// 事件效果通道目录 —— 把「响应事件后到底做了什么」归一化为可比较的通道。
/// 冲突判断基于「同一事件 + 同一独占通道」，而不是简单看是否订阅了同一事件。
/// </summary>
public static class EventChannelCatalog
{
    /// <summary>前台气泡展示（独占：气泡同时只能展示一份内容）。</summary>
    public const string UiBubble = "ui.bubble";

    /// <summary>后台任务/脚本执行（可叠加）。</summary>
    public const string BackgroundAction = "background.action";

    /// <summary>未声明通道时的通用通道（保守按独占处理）。</summary>
    public const string Generic = "generic";

    private static readonly IReadOnlyList<EventChannelDefinition> Definitions =
    [
        new(UiBubble, EventChannelPolicy.Exclusive, "Localization.Events.ChannelUiBubble"),
        new(BackgroundAction, EventChannelPolicy.Additive, "Localization.Events.ChannelBackgroundAction"),
        new(Generic, EventChannelPolicy.Exclusive, "Localization.Events.ChannelGeneric"),
    ];

    public static IReadOnlyList<EventChannelDefinition> All => Definitions;

    /// <summary>按 key 查找通道定义；未知通道按独占处理并以其 key 作为显示名回退。</summary>
    public static EventChannelDefinition Resolve(string? key)
    {
        var normalized = Normalize(key);
        foreach (var definition in Definitions)
        {
            if (string.Equals(definition.Key, normalized, StringComparison.Ordinal))
                return definition;
        }
        return new EventChannelDefinition(normalized, EventChannelPolicy.Exclusive, normalized);
    }

    public static string Normalize(string? key) =>
        string.IsNullOrWhiteSpace(key) ? Generic : key.Trim();
}

/// <summary>事件目录项：事件名与其本地化显示键。</summary>
public sealed record EventDefinition(string Name, string DisplayKey);

/// <summary>常用事件目录 —— 宿主用它生成本地化提示，不再硬编码事件文案。</summary>
public static class EventCatalog
{
    private static readonly IReadOnlyList<EventDefinition> Definitions =
    [
        new(EventNames.PetHoverEntered, "Localization.Events.PetHoverEntered"),
        new(EventNames.PetHoverExited, "Localization.Events.PetHoverExited"),
        new(EventNames.PetClicked, "Localization.Events.PetClicked"),
        new(EventNames.PetDoubleClicked, "Localization.Events.PetDoubleClicked"),
    ];

    public static IReadOnlyList<EventDefinition> All => Definitions;

    public static EventDefinition? Find(string eventName) =>
        Definitions.FirstOrDefault(definition =>
            string.Equals(definition.Name, eventName, StringComparison.Ordinal));
}

/// <summary>一条当前生效的事件冲突：同一事件上多个插件占用了同一个独占效果通道。</summary>
public sealed record PluginEventConflict(
    string EventName,
    string Channel,
    IReadOnlyList<string> PluginNames);

/// <summary>当前冲突快照变化时的事件参数。</summary>
public sealed class PluginEventConflictsChangedEventArgs(IReadOnlyList<PluginEventConflict> conflicts) : EventArgs
{
    public IReadOnlyList<PluginEventConflict> Conflicts { get; } = conflicts;
}
