using System.Globalization;
using TodoPlugin.Core;
using Avalonia.Media;

namespace TodoPlugin.Views;

/// <summary>
/// 待办看板纯逻辑 —— 状态/日期筛选、日期健康度、日期格式化与配色。
/// 不依赖任何控件，便于单测与复用；跨平台颜色解析走 Avalonia.Media.Color。
/// </summary>
public static class TodoBoardLogic
{
    public static bool MatchesStatus(TodoRowData item, string statusFilter) => statusFilter switch
    {
        "all" => true,
        "done" => item.Done,
        _ => !item.Done,
    };

    public static bool MatchesDate(TodoRowData item, string? selectedDate) =>
        selectedDate is null || item.CreatedDate == selectedDate;

    public static TodoDateHealth? HealthFor(IEnumerable<TodoRowData> all, string? date)
    {
        if (date is null) return null;

        var items = all.Where(item => item.CreatedDate == date).ToList();
        if (items.Count == 0) return null;

        if (items.Any(item =>
                !item.Done
                && string.Equals(item.Priority, TodoPriority.High, StringComparison.OrdinalIgnoreCase)))
            return TodoDateHealth.Red;

        return items.All(item => item.Done)
            ? TodoDateHealth.Green
            : TodoDateHealth.Yellow;
    }

    public static DateOnly ParseDate(string key) =>
        DateOnly.ParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string FormatDate(string key) =>
        DateOnly.TryParse(key, out var date) ? date.ToString("MM-dd") : key;

    public static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    public static Color HealthColor(TodoDateHealth health) => Color.Parse(health switch
    {
        TodoDateHealth.Green => "#22C55E",
        TodoDateHealth.Yellow => "#EAB308",
        _ => "#EF4444",
    });

    public static IBrush HealthBrush(TodoDateHealth health) => new SolidColorBrush(HealthColor(health));
}
