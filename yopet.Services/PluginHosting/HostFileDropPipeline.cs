using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>文件拖放责任链 —— 按优先级依次询问处理器，直到有处理器认领。</summary>
internal sealed class HostFileDropPipeline(
    IPluginLogger logger,
    Action<string, string> showThought,
    IEventBus bus)
{
    private readonly Lock _gate = new();
    private readonly List<IFileDropHandler> _handlers = [];

    /// <summary>已注册的文件处理器快照（按优先级降序）。</summary>
    public IReadOnlyList<IFileDropHandler> Handlers
    {
        get
        {
            lock (_gate)
                return [.. _handlers.OrderByDescending(h => h.Priority)];
        }
    }

    public void Register(IFileDropHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate)
        {
            _handlers.Remove(handler);
            _handlers.Add(handler);
        }
    }

    public void Clear()
    {
        lock (_gate) _handlers.Clear();
    }

    /// <summary>
    /// 运行文件处理管线：按优先级依次执行认领的处理器，直到有处理器置 Handled。
    /// </summary>
    /// <returns>true=已被处理（调用方不要再弹径向菜单）</returns>
    public async Task<bool> RunAsync(
        IReadOnlyList<string> paths, ItemType itemType, CancellationToken cancellationToken = default)
    {
        if (paths.Count == 0) return false;

        IFileDropHandler[] candidates;
        lock (_gate)
        {
            candidates = _handlers.Count == 0 ? [] : [.. _handlers];
        }
        if (candidates.Length == 0) return false;

        var context = new FileDropContext(paths, itemType);

        foreach (var handler in candidates.OrderByDescending(h => h.Priority))
        {
            bool claimed;
            try { claimed = handler.CanHandle(context); }
            catch (Exception ex)
            {
                logger.Error($"文件处理器判定失败 [{handler.GetType().Name}]", ex);
                continue;
            }
            if (!claimed) continue;

            try
            {
                await handler.HandleAsync(context, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.Error($"文件处理器执行失败 [{handler.GetType().Name}]", ex);
                continue;
            }

            if (context.Handled)
            {
                if (!string.IsNullOrWhiteSpace(context.Result))
                    showThought("📂", context.Result!);
                bus.Publish(new FilesDroppedEvent(paths, true));
                return true;
            }
        }

        return context.Handled;
    }
}
