using System.Text;
using TodoPlugin.Core;

namespace TodoPlugin.Report;

/// <summary>把待办清单导出成一份 Markdown 日报（不是邮件的完整复述，只是可执行清单）。</summary>
public static class TodoDigestRenderer
{
    public static string Render(IReadOnlyList<TodoItem> items, DateTimeOffset now)
    {
        var open = items.Where(item => item.Status is TodoStatus.Open or TodoStatus.Doing).ToList();
        var done = items.Where(item => item.Status == TodoStatus.Done).ToList();
        var stats = TodoStore.ComputeStats(items, now);

        var builder = new StringBuilder();
        builder.Append("# 待办日报 · ").Append(now.ToLocalTime().ToString("yyyy-MM-dd")).AppendLine();
        builder.AppendLine();

        builder.AppendLine("## 统计");
        builder.AppendLine();
        builder.AppendLine($"- 待办 **{stats.Open}** / 进行中 **{stats.Doing}** / 已完成 **{stats.Done}** / 已取消 **{stats.Cancelled}**");
        builder.AppendLine($"- 逾期 **{stats.Overdue}**");
        builder.AppendLine($"- 来源：邮件 **{items.Count(item => item.Source == "email")}** / 手动 **{items.Count(item => item.Source == "manual")}**");
        builder.AppendLine();

        var highlights = BuildHighlights(open, now).Take(3).ToList();
        builder.AppendLine("## 今日关注");
        builder.AppendLine();
        if (highlights.Count == 0)
        {
            builder.AppendLine("无。");
        }
        else
        {
            foreach (var item in highlights)
                builder.AppendLine($"- {FormatTitle(item)}：{FirstLine(item.Description)}");
        }

        builder.AppendLine();
        AppendSection(builder, "待办", open.Where(item => item.Status == TodoStatus.Open), now);
        AppendSection(builder, "进行中", open.Where(item => item.Status == TodoStatus.Doing), now);

        builder.AppendLine();
        builder.AppendLine("## 近两天完成");
        builder.AppendLine();
        var recentDone = done
            .Where(item => item.CompletedAt is { } completed && completed >= now.AddDays(-2))
            .OrderByDescending(item => item.CompletedAt)
            .ToList();
        if (recentDone.Count == 0)
        {
            builder.AppendLine("无。");
        }
        else
        {
            foreach (var item in recentDone)
                builder.AppendLine($"- [x] {FormatTitle(item)}（完成于 {item.CompletedAt?.ToLocalTime():MM-dd HH:mm}）");
        }

        builder.AppendLine();
        builder.AppendLine("---");
        builder.AppendLine();
        builder.AppendLine("**数据口径**：由 yopet 待办插件基于本地待办文件生成；邮件条目由汇总引擎从导入的邮件中提炼，只有需要本人行动的邮件会进入清单。");

        return builder.ToString();
    }

    public static string Write(IReadOnlyList<TodoItem> items, DateTimeOffset now, string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        var markdown = Render(items, now);
        var temp = path + ".tmp";
        File.WriteAllText(temp, markdown, new UTF8Encoding(false));
        File.Move(temp, path, true);
        return path;
    }

    private static void AppendSection(StringBuilder builder, string title, IEnumerable<TodoItem> items, DateTimeOffset now)
    {
        var list = TodoStore.Ordered(items).ToList();

        builder.AppendLine();
        builder.AppendLine($"## {title}");
        builder.AppendLine();

        if (list.Count == 0)
        {
            builder.AppendLine("无。");
            return;
        }

        foreach (var item in list)
        {
            builder.Append("- [ ] ").Append(FormatTitle(item));

            var meta = new List<string>();
            if (!string.IsNullOrWhiteSpace(item.DueAt))
                meta.Add((item.IsOverdue(now) ? "已逾期 " : "截止 ") + item.DueAt);
            if (item.Tags.Count > 0) meta.Add(string.Join(" / ", item.Tags));
            if (!string.IsNullOrWhiteSpace(item.Source)) meta.Add("来源 " + item.Source);
            if (meta.Count > 0) builder.Append(" — ").Append(string.Join(" · ", meta));

            builder.AppendLine();

            var description = FirstLine(item.Description);
            if (description.Length > 0)
                builder.Append("  - ").AppendLine(description);

            if (!string.IsNullOrWhiteSpace(item.SourceRef))
                builder.Append("  - [打开来源](").Append(item.SourceRef).AppendLine(")");
        }
    }

    private static IEnumerable<TodoItem> BuildHighlights(IReadOnlyList<TodoItem> open, DateTimeOffset now) =>
        open
            .OrderByDescending(item => item.IsOverdue(now))
            .ThenBy(item => TodoPriority.Order(item.Priority))
            .ThenBy(item => string.IsNullOrWhiteSpace(item.DueAt) ? "9999-12-31" : item.DueAt, StringComparer.Ordinal)
            .ThenByDescending(item => item.UpdatedAt);

    private static string FormatTitle(TodoItem item)
    {
        var priority = item.Priority switch
        {
            TodoPriority.High => "**高** ",
            TodoPriority.Low => "低 ",
            _ => "",
        };

        return priority + item.Title;
    }

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var line = text.Replace("\r\n", "\n").Split('\n').FirstOrDefault(part => part.Trim().Length > 0) ?? "";
        return line.Length <= 120 ? line.Trim() : line[..120].Trim() + "…";
    }
}
