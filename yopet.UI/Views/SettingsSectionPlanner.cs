using yopet.Sdk;

namespace yopet.UI.Views;

/// <summary>
/// 统一设置中心的纯逻辑 —— 分区过滤/排序、选中项回退、cron 预设。
/// 不依赖控件，便于单测与后续跨平台设置页复用。
/// </summary>
public static class SettingsSectionPlanner
{
    /// <summary>过滤隐藏分区并排序：setting 置顶，其次按插件名与标题本地化排序。</summary>
    public static IReadOnlyList<PluginConfigSection> Order(IEnumerable<PluginConfigSection> sections) =>
        sections
            .Where(section => !section.HideFromSettings)
            .OrderByDescending(section => section.Key == "setting")
            .ThenBy(section => section.PluginName ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(section => section.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>
    /// 计算选中索引：优先保留上一项（忽略大小写），找不到或未指定时回退到 setting，再回退到第一项；空列表返回 -1。
    /// </summary>
    public static int ResolveSelection(IReadOnlyList<PluginConfigSection> ordered, string? selectedKey)
    {
        if (ordered.Count == 0) return -1;

        var defaultIndex = 0;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Key == "setting")
            {
                defaultIndex = i;
                break;
            }
        }

        if (string.IsNullOrEmpty(selectedKey)) return defaultIndex;

        for (var i = 0; i < ordered.Count; i++)
        {
            if (string.Equals(ordered[i].Key, selectedKey, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return defaultIndex;
    }

    public static List<PluginConfigOption> DefaultCronPresets() =>
    [
        new() { Label = "Every 5 minutes", Value = "*/5 * * * *" },
        new() { Label = "Every 10 minutes", Value = "*/10 * * * *" },
        new() { Label = "Every hour", Value = "0 * * * *" },
        new() { Label = "Every day at 9", Value = "0 9 * * *" },
        new() { Label = "Every Monday at 9", Value = "0 9 * * 1" },
    ];
}
