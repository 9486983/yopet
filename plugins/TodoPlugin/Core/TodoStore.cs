using System.Text.Encodings.Web;
using System.Text.Json;

namespace TodoPlugin.Core;

public enum TodoDraftResult
{
    Added,
    Updated,
    Skipped,
}

public sealed record TodoStats(int Open, int Doing, int Done, int Cancelled, int Overdue);

/// <summary>
/// 待办存储 —— 单个 JSON 文件，原子写入。
/// 所有来源都走 <see cref="AddOrUpdate"/>，由 SourceKey 负责幂等导入。
/// </summary>
public sealed class TodoStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _gate = new();
    private readonly string _path;
    private List<TodoItem>? _items;

    public TodoStore(string path)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
    }

    public string Path => _path;

    /// <summary>丢弃内存缓存，下次读取重新从磁盘加载（用户可能手动改过 JSON）。</summary>
    public void Reload()
    {
        lock (_gate)
        {
            _items = null;
        }
    }

    public IReadOnlyList<TodoItem> All
    {
        get
        {
            lock (_gate)
            {
                return Ordered(LoadUnsafe()).ToList();
            }
        }
    }

    public TodoStats Stats(DateTimeOffset now) => ComputeStats(All, now);

    public static TodoStats ComputeStats(IEnumerable<TodoItem> items, DateTimeOffset now)
    {
        var list = items.ToList();
        return new TodoStats(
            list.Count(item => item.Status == TodoStatus.Open),
            list.Count(item => item.Status == TodoStatus.Doing),
            list.Count(item => item.Status == TodoStatus.Done),
            list.Count(item => item.Status == TodoStatus.Cancelled),
            list.Count(item => item.IsOverdue(now)));
    }

    public IReadOnlyList<TodoItem> Query(IEnumerable<string> statuses)
    {
        var allowed = statuses.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return All.Where(item => allowed.Count == 0 || allowed.Contains(item.Status)).ToList();
    }

    public TodoDraftResult AddOrUpdate(TodoDraft draft, DateTimeOffset now)
    {
        lock (_gate)
        {
            var items = LoadUnsafe();
            var existing = FindExisting(items, draft);

            if (existing is null)
            {
                // 会话回复不是新任务：没有对应原待办时不要凭空新增一条
                if (draft.IsReply) return TodoDraftResult.Skipped;

                items.Add(draft.ToItem(now));
                SaveUnsafe(items);
                return TodoDraftResult.Added;
            }

            // 已完成 / 已取消的条目不因为再次导入而复活
            if (TodoStatus.IsClosed(existing.Status)) return TodoDraftResult.Skipped;

            // 同一会话的后续消息只刷新来源链接，保留原始标题和描述；
            // 否则回复内容会把 12-11 的原待办覆盖掉。
            if (IsThreadFollowUp(existing, draft))
            {
                if (!string.IsNullOrWhiteSpace(draft.SourceRef)) existing.SourceRef = draft.SourceRef;
                if (!string.IsNullOrWhiteSpace(draft.Engine)) existing.Engine = draft.Engine;
                existing.UpdatedAt = now;
                SaveUnsafe(items);
                return TodoDraftResult.Updated;
            }

            existing.Title = string.IsNullOrWhiteSpace(draft.Title) ? existing.Title : draft.Title.Trim();
            if (!string.IsNullOrWhiteSpace(draft.Description)) existing.Description = draft.Description.Trim();
            if (!string.IsNullOrWhiteSpace(draft.DueAt)) existing.DueAt = TodoDraft.NormalizeDueAt(draft.DueAt);
            existing.ReceivedAt ??= draft.ReceivedAt;
            existing.Priority = TodoPriority.Normalize(string.IsNullOrWhiteSpace(draft.Priority) ? existing.Priority : draft.Priority);
            existing.Tags = existing.Tags
                .Concat(draft.Tags)
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(6)
                .ToList();
            if (!string.IsNullOrWhiteSpace(draft.SourceRef)) existing.SourceRef = draft.SourceRef;
            if (!string.IsNullOrWhiteSpace(draft.Category)) existing.Category = draft.Category;
            existing.Focus |= draft.Focus;
            if (!string.IsNullOrWhiteSpace(draft.Engine)) existing.Engine = draft.Engine;
            existing.UpdatedAt = now;

            SaveUnsafe(items);
            return TodoDraftResult.Updated;
        }
    }

    public TodoItem? GetById(string id)
    {
        lock (_gate)
        {
            return LoadUnsafe().FirstOrDefault(item => item.Id == id);
        }
    }

    /// <summary>按 Id 更新；不存在则插入（编辑页的新建与保存共用一条路径）。</summary>
    public bool Upsert(TodoItem item, DateTimeOffset now)
    {
        lock (_gate)
        {
            var items = LoadUnsafe();
            var index = items.FindIndex(existing => existing.Id == item.Id);

            if (TodoStatus.IsClosed(item.Status))
                item.CompletedAt ??= now;
            else
                item.CompletedAt = null;

            item.UpdatedAt = now;

            if (index < 0)
            {
                if (item.CreatedAt == default) item.CreatedAt = now;
                items.Add(item);
            }
            else
            {
                item.CreatedAt = items[index].CreatedAt;
                items[index] = item;
            }

            SaveUnsafe(items);
            return true;
        }
    }

    public bool Update(TodoItem item, DateTimeOffset now)
    {
        lock (_gate)
        {
            var items = LoadUnsafe();
            var index = items.FindIndex(existing => existing.Id == item.Id);
            if (index < 0) return false;

            item.UpdatedAt = now;
            if (TodoStatus.IsClosed(item.Status))
                item.CompletedAt ??= now;
            else
                item.CompletedAt = null;

            items[index] = item;
            SaveUnsafe(items);
            return true;
        }
    }

    public bool SetStatus(string id, string status, DateTimeOffset now)
    {
        lock (_gate)
        {
            var items = LoadUnsafe();
            var item = items.FirstOrDefault(existing => existing.Id == id);
            if (item is null) return false;

            item.Status = TodoStatus.Normalize(status);
            item.UpdatedAt = now;
            item.CompletedAt = TodoStatus.IsClosed(item.Status) ? now : null;

            SaveUnsafe(items);
            return true;
        }
    }

    /// <summary>按来源键更新状态；用于同事回复“已修复”时自动完成原有待办。</summary>
    public bool SetStatusBySourceKey(string sourceKey, string status, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(sourceKey)) return false;

        lock (_gate)
        {
            var items = LoadUnsafe();
            var item = items.FirstOrDefault(existing =>
                existing.SourceKey.Equals(sourceKey, StringComparison.OrdinalIgnoreCase));
            if (item is null || TodoStatus.IsClosed(item.Status)) return false;

            item.Status = TodoStatus.Normalize(status);
            item.UpdatedAt = now;
            item.CompletedAt = TodoStatus.IsClosed(item.Status) ? now : null;

            SaveUnsafe(items);
            return true;
        }
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            var items = LoadUnsafe();
            var removed = items.RemoveAll(item => item.Id == id) > 0;
            if (removed) SaveUnsafe(items);
            return removed;
        }
    }

    /// <summary>
    /// 邮件一旦绑定到 DevOps 票据，以票据为准：把之前由这些邮件生成的未完成待办吸收掉，
    /// 避免待办清单里同时出现「邮件待办」和「同名票据」两条重复项。已完成/已取消的保留作历史。
    /// </summary>
    public int RemoveActiveBySourceKeys(IEnumerable<string> sourceKeys, DateTimeOffset now)
    {
        var keys = sourceKeys
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.Count == 0) return 0;

        lock (_gate)
        {
            var items = LoadUnsafe();
            var removed = items.RemoveAll(item =>
                !TodoStatus.IsClosed(item.Status)
                && keys.Contains(item.SourceKey));

            if (removed == 0) return 0;

            SaveUnsafe(items);
            return removed;
        }
    }

    private static bool IsThreadFollowUp(TodoItem existing, TodoDraft draft)
    {
        if (!string.Equals(existing.Source, "email", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(draft.Source, "email", StringComparison.OrdinalIgnoreCase))
            return false;

        if (draft.IsReply) return true;

        // 有些 Outlook 行会丢掉 Re: 前缀，但同一会话的新邮件时间一定更晚。
        var previous = existing.ReceivedAt ?? existing.CreatedAt;
        return draft.ReceivedAt is { } incoming && incoming > previous;
    }

    private static TodoItem? FindExisting(List<TodoItem> items, TodoDraft draft)
    {
        // 手动创建永远是新的一条：完成后再建同名待办是正常操作
        if (draft.Source.Equals("manual", StringComparison.OrdinalIgnoreCase)) return null;

        if (!string.IsNullOrWhiteSpace(draft.SourceKey))
        {
            var byKey = items.FirstOrDefault(item =>
                item.SourceKey.Equals(draft.SourceKey, StringComparison.OrdinalIgnoreCase));
            if (byKey is not null) return byKey;
        }

        var title = draft.Title.Trim();
        return items.FirstOrDefault(item =>
            item.Source.Equals(draft.Source, StringComparison.OrdinalIgnoreCase)
            && string.Equals(item.Title.Trim(), title, StringComparison.OrdinalIgnoreCase));
    }

    public static IEnumerable<TodoItem> Ordered(IEnumerable<TodoItem> items) =>
        items
            .OrderBy(item => TodoStatus.IsClosed(item.Status) ? 1 : 0)
            .ThenBy(item => TodoPriority.Order(item.Priority))
            .ThenBy(item => string.IsNullOrWhiteSpace(item.DueAt) ? "9999-12-31" : item.DueAt, StringComparer.Ordinal)
            .ThenByDescending(item => item.UpdatedAt);

    private List<TodoItem> LoadUnsafe()
    {
        if (_items is not null) return _items;

        try
        {
            if (!File.Exists(_path))
                return _items = new List<TodoItem>();

            var json = File.ReadAllText(_path);
            _items = JsonSerializer.Deserialize<List<TodoItem>>(json, JsonOptions) ?? new List<TodoItem>();

            // 用户可能手动编辑 JSON，空字段在这里统一兜底
            foreach (var item in _items)
            {
                if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N")[..12];
                item.Title ??= "";
                item.Description ??= "";
                item.Status = TodoStatus.Normalize(item.Status);
                item.Priority = TodoPriority.Normalize(item.Priority);
                item.Tags ??= new List<string>();
                item.Source = string.IsNullOrWhiteSpace(item.Source) ? "manual" : item.Source;
                item.SourceKey ??= "";
                item.SourceRef ??= "";
                item.Category ??= "";
                item.Engine ??= "";
            }
        }
        catch (Exception)
        {
            // 文件损坏时保留现场，不静默覆盖用户数据
            try
            {
                if (File.Exists(_path))
                    File.Move(_path, _path + ".bad-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true);
            }
            catch (Exception)
            {
                // ignored
            }

            _items = new List<TodoItem>();
        }

        return _items;
    }

    private void SaveUnsafe(List<TodoItem> items)
    {
        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(items, JsonOptions);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, _path, true);
    }
}
