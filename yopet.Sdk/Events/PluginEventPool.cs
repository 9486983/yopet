namespace yopet.Sdk;

/// <summary>
/// 插件事件池 —— 常用事件（宠物悬浮、单击、双击等）统一在此注册与管理。
///
/// 规则：
///   1. 按事件名归组、按插件名注册/注销（插件卸载时 <see cref="UnregisterAll"/> 一键清空）；
///   2. 同一事件允许多个插件共存（按注册顺序生效）；
///   3. 冲突判断基于「事件 + 效果通道」：只有同一事件上多个插件占用同一个非叠加通道时才算冲突，
///      例如两个插件都抢占前台气泡，而后台脚本与前台气泡可以并存；
///   4. 冲突变化通过 <see cref="ConflictsChanged"/> 发布快照，文案由宿主本地化，不在 SDK 内写死；
///   5. 「认领型」处理器（<see cref="RegisterClaim"/>）在发布时先按注册顺序询问，返回 true 即接管本次事件、
///      跳过普通订阅者；它们不参与冲突统计（本来就是按条件临时接管）。
///
/// 线程安全；对外执行类方法（<see cref="InvokeCombinedText"/>、发布）在锁外调用用户委托。
/// </summary>
public sealed class PluginEventPool
{
    private sealed record Entry(string PluginName, Delegate Handler, string Channel, bool Claim = false);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, List<Entry>> _events = new();
    private IReadOnlyList<PluginEventConflict> _lastConflicts = [];

    /// <summary>当前生效冲突快照变化时触发。</summary>
    public event EventHandler<PluginEventConflictsChangedEventArgs>? ConflictsChanged;

    /// <summary>
    /// 注册事件处理器（未声明效果通道，归入通用独占通道以保守检测冲突）。
    /// 保留三参重载以兼容旧二进制调用方。
    /// </summary>
    public void Register<T>(string pluginName, string eventName, T handler) where T : Delegate
        => Register(pluginName, eventName, handler, channel: null);

    /// <summary>
    /// 注册事件处理器。同一插件重复注册同名事件时覆盖旧处理器（不视为跨插件冲突）。
    /// </summary>
    /// <param name="pluginName">插件名</param>
    /// <param name="eventName">事件名（建议使用 <see cref="EventNames"/> 常量）</param>
    /// <param name="handler">处理器</param>
    /// <param name="channel">响应事件占用的效果通道（见 <see cref="EventChannelCatalog"/>）；未声明归入通用独占通道</param>
    public void Register<T>(
        string pluginName,
        string eventName,
        T handler,
        string? channel) where T : Delegate
    {
        if (string.IsNullOrWhiteSpace(pluginName)) throw new ArgumentNullException(nameof(pluginName));
        if (string.IsNullOrWhiteSpace(eventName)) throw new ArgumentNullException(nameof(eventName));
        if (handler is null) throw new ArgumentNullException(nameof(handler));

        PutEntry(eventName, new Entry(pluginName, handler, EventChannelCatalog.Normalize(channel)));
    }

    /// <summary>
    /// 注册「认领型」处理器：<see cref="Publish"/> 时先按注册顺序询问它们，返回 true 表示本次事件由它接管，
    /// 不再调用普通订阅者（也不产生独占通道冲突提示）；全部返回 false 时照旧调用普通订阅者。
    /// 用于「满足条件才临时接管」的交互，例如「耳机已连接时，宠物单击气泡换成自己的页面」。
    /// 同一插件在同一事件上只保留一个处理器（后注册的覆盖先注册的，认领型和普通型一起算）。
    /// </summary>
    public void RegisterClaim(string pluginName, string eventName, Func<bool> handler)
    {
        if (string.IsNullOrWhiteSpace(pluginName)) throw new ArgumentNullException(nameof(pluginName));
        if (string.IsNullOrWhiteSpace(eventName)) throw new ArgumentNullException(nameof(eventName));
        if (handler is null) throw new ArgumentNullException(nameof(handler));

        PutEntry(eventName, new Entry(pluginName, handler, Channel: "", Claim: true));
    }

    private void PutEntry(string eventName, Entry entry)
    {
        IReadOnlyList<PluginEventConflict>? changed;

        lock (_lock)
        {
            if (!_events.TryGetValue(eventName, out var list))
            {
                list = [];
                _events[eventName] = list;
            }

            var idx = list.FindIndex(e => e.PluginName == entry.PluginName);
            if (idx >= 0)
                list[idx] = entry;
            else
                list.Add(entry);

            changed = RecomputeConflictsLocked();
        }

        RaiseIfChanged(changed);
    }

    /// <summary>注销指定插件注册的指定事件</summary>
    public void Unregister(string pluginName, string eventName)
    {
        IReadOnlyList<PluginEventConflict>? changed = null;
        lock (_lock)
        {
            if (!_events.TryGetValue(eventName, out var list)) return;
            if (list.RemoveAll(e => e.PluginName == pluginName) == 0) return;
            if (list.Count == 0) _events.Remove(eventName);
            changed = RecomputeConflictsLocked();
        }

        RaiseIfChanged(changed);
    }

    /// <summary>注销指定插件的全部事件（插件卸载/退出时调用）</summary>
    public void UnregisterAll(string pluginName)
    {
        IReadOnlyList<PluginEventConflict>? changed = null;
        lock (_lock)
        {
            var removedAny = false;
            var emptied = new List<string>();
            foreach (var (eventName, list) in _events)
            {
                if (list.RemoveAll(e => e.PluginName == pluginName) <= 0) continue;
                removedAny = true;
                if (list.Count == 0) emptied.Add(eventName);
            }
            foreach (var key in emptied) _events.Remove(key);
            if (!removedAny) return;
            changed = RecomputeConflictsLocked();
        }

        RaiseIfChanged(changed);
    }

    /// <summary>获取事件处理器快照（按注册顺序，可安全在锁外调用）</summary>
    public IReadOnlyList<(string PluginName, Delegate Handler)> GetHandlers(string eventName)
    {
        var entries = GetEntries(eventName);
        var handlers = new List<(string, Delegate)>(entries.Count);
        foreach (var entry in entries)
            handlers.Add((entry.PluginName, entry.Handler));
        return handlers;
    }

    /// <summary>取某事件的处理器快照（含认领标记）；锁外遍历，不受后续注册/注销影响。</summary>
    private List<Entry> GetEntries(string eventName)
    {
        lock (_lock)
        {
            return _events.TryGetValue(eventName, out var list) ? list.ToList() : [];
        }
    }

    /// <summary>当前生效的冲突快照。</summary>
    public IReadOnlyList<PluginEventConflict> GetConflicts()
    {
        lock (_lock) return _lastConflicts;
    }

    /// <summary>
    /// 合并调用指定事件的所有 <see cref="Func{TResult}"/> 处理器并拼接文本（适用于悬浮提示等多文本合并场景）。
    /// 处理器在锁外按注册顺序调用，单个处理器异常不影响其余。
    /// </summary>
    public string InvokeCombinedText(string eventName, string separator = "\n")
    {
        var handlers = GetHandlers(eventName);
        var parts = new List<string>(handlers.Count);
        foreach (var (_, handler) in handlers)
        {
            if (handler is not Func<string> provider) continue;
            try
            {
                var text = provider();
                if (!string.IsNullOrWhiteSpace(text)) parts.Add(text);
            }
            catch
            {
                // 单个处理器失败不影响其他处理器
            }
        }
        return string.Join(separator, parts);
    }

    /// <summary>
    /// 触发指定事件：先按注册顺序询问认领型处理器（<see cref="RegisterClaim"/>），有谁返回 true 就结束、不再调用普通订阅者；
    /// 没人认领时按注册顺序调用所有 <see cref="Action"/> 订阅者。单个处理器异常不影响其余。
    /// </summary>
    public void Publish(string eventName)
    {
        var entries = GetEntries(eventName);

        foreach (var entry in entries)
        {
            if (!entry.Claim || entry.Handler is not Func<bool> claim)
                continue;

            bool taken;
            try { taken = claim(); }
            catch { taken = false; }
            if (taken) return;
        }

        foreach (var entry in entries)
        {
            if (entry.Claim || entry.Handler is not Action action) continue;
            try { action(); }
            catch { /* 单个订阅者失败不影响其他 */ }
        }
    }

    /// <summary>重新计算冲突；返回 null 表示快照未变化。</summary>
    private IReadOnlyList<PluginEventConflict>? RecomputeConflictsLocked()
    {
        var next = new List<PluginEventConflict>();

        foreach (var (eventName, entries) in _events)
        {
            // 认领型处理器按条件临时接管，不算独占冲突
            foreach (var group in entries.Where(e => !e.Claim).GroupBy(e => e.Channel))
            {
                var definition = EventChannelCatalog.Resolve(group.Key);
                if (definition.Policy == EventChannelPolicy.Additive) continue;

                var pluginNames = group
                    .Select(e => e.PluginName)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (pluginNames.Count > 1)
                    next.Add(new PluginEventConflict(eventName, definition.Key, pluginNames));
            }
        }

        next.Sort(static (a, b) =>
        {
            var byEvent = StringComparer.Ordinal.Compare(a.EventName, b.EventName);
            return byEvent != 0 ? byEvent : StringComparer.Ordinal.Compare(a.Channel, b.Channel);
        });

        if (ConflictsEqual(_lastConflicts, next)) return null;
        _lastConflicts = next;
        return next;
    }

    private static bool ConflictsEqual(
        IReadOnlyList<PluginEventConflict> left,
        IReadOnlyList<PluginEventConflict> right)
    {
        if (left.Count != right.Count) return false;
        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a.EventName != b.EventName || a.Channel != b.Channel) return false;
            if (!a.PluginNames.SequenceEqual(b.PluginNames, StringComparer.Ordinal)) return false;
        }
        return true;
    }

    private void RaiseIfChanged(IReadOnlyList<PluginEventConflict>? conflicts)
    {
        if (conflicts != null)
            ConflictsChanged?.Invoke(this, new PluginEventConflictsChangedEventArgs(conflicts));
    }
}

/// <summary>常用插件事件名常量 —— 新事件接入事件池时在此登记，避免魔法字符串</summary>
public static class EventNames
{
    /// <summary>宠物悬浮进入：鼠标进入宠物时触发，handler 类型 <see cref="Action"/>（插件在此启动悬浮展示）</summary>
    public const string PetHoverEntered = "pet.hover.entered";

    /// <summary>宠物悬浮离开：鼠标离开宠物时触发，handler 类型 <see cref="Action"/>（插件在此停止悬浮展示）</summary>
    public const string PetHoverExited = "pet.hover.exited";

    /// <summary>宠物单击：单击宠物时触发，handler 类型 <see cref="Action"/>（插件可响应单击）</summary>
    public const string PetClicked = "pet.clicked";

    /// <summary>宠物双击：双击宠物时触发，handler 类型 <see cref="Action"/>（插件可响应双击）</summary>
    public const string PetDoubleClicked = "pet.doubleclicked";
}
