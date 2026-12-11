namespace Automation;

/// <summary>把一段取消逻辑包成 <see cref="IDisposable"/>，用于事件订阅的生命周期管理。</summary>
internal sealed class ActionDisposable(Action dispose) : IDisposable
{
    private Action? _dispose = dispose;

    public void Dispose()
    {
        var action = _dispose;
        _dispose = null;
        action?.Invoke();
    }
}
