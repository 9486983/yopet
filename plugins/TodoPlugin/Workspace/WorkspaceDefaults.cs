using TodoPlugin.Devops;

namespace TodoPlugin.Workspace;

/// <summary>
/// 工作区默认优先显示的票据类型 / 状态。数据仍然全部加载，
/// 只是默认视图先用这两组值过滤；用户可以切换到全部或单独某个类型/状态（如 Retest、Fixed）。
/// </summary>
public static class WorkspaceDefaults
{
    public const string FilterDefault = "default";
    public const string FilterAll = "all";

    public static readonly IReadOnlyList<string> Types = new[] { "Bug", "Defect", "Requirement" };

    public static readonly IReadOnlyList<string> States = new[]
    {
        "Active", "Failed", "Fixed", "In Progress", "New", "Not Started",
    };

    public static bool IsDefaultType(string? type) =>
        !string.IsNullOrWhiteSpace(type)
        && Types.Any(item => item.Equals(type.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsDefaultState(string? state) =>
        !string.IsNullOrWhiteSpace(state)
        && States.Any(item => item.Equals(state.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool MatchesType(string? ticketType, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter) || filter == FilterDefault) return IsDefaultType(ticketType);
        if (filter == FilterAll) return true;
        return string.Equals(ticketType?.Trim(), filter.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesState(string? ticketState, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter) || filter == FilterDefault) return IsDefaultState(ticketState);
        if (filter == FilterAll) return true;
        return string.Equals(ticketState?.Trim(), filter.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesTicket(DevopsTicket ticket, string? typeFilter, string? stateFilter) =>
        MatchesType(ticket.WorkItemType, typeFilter) && MatchesState(ticket.State, stateFilter);

    /// <summary>类型下拉项：默认 / 全部 + 已加载到的所有类型（默认类型排前面）。</summary>
    public static IReadOnlyList<string> BuildTypeOptions(IEnumerable<DevopsTicket> tickets)
    {
        var set = new HashSet<string>(Types, StringComparer.OrdinalIgnoreCase);
        foreach (var ticket in tickets)
        {
            var type = ticket.WorkItemType?.Trim();
            if (!string.IsNullOrWhiteSpace(type)) set.Add(type);
        }

        return Types
            .Concat(set.Where(item => !Types.Any(defaultType => defaultType.Equals(item, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>状态下拉项：默认 / 全部 + 已加载到的所有状态（默认状态排前面）。</summary>
    public static IReadOnlyList<string> BuildStateOptions(IEnumerable<DevopsTicket> tickets)
    {
        var set = new HashSet<string>(States, StringComparer.OrdinalIgnoreCase);
        foreach (var ticket in tickets)
        {
            var state = ticket.State?.Trim();
            if (!string.IsNullOrWhiteSpace(state)) set.Add(state);
        }

        return States
            .Concat(set.Where(item => !States.Any(defaultState => defaultState.Equals(item, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
            .ToList();
    }
}
