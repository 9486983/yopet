using yopet.Sdk;
using yopet.Services.Sessions;

namespace yopet.Services.PluginHosting;

/// <summary>多步会话协调器 —— 同一时间只允许一个活跃会话，启动时自动激活同名文件动作。</summary>
internal sealed class HostSessionManager(HostActionStore store)
{
    private volatile ISession? _current;

    public ISession? Current => _current;

    public Action<ISession>? Started { get; set; }

    public Action? Ended { get; set; }

    public ISession Start(string title)
    {
        // 如有现有会话，先结束
        _current?.Cancel();

        var session = new SessionImpl(title);
        session.OnEndRequested = End;
        _current = session;

        // 自动激活同名的文件动作
        var match = store.FindFileAction(title);
        if (match != null)
            store.ActivatedAction = match;

        Started?.Invoke(session);
        // 不设置任务运行态 —— 进度环由 RunWithAnimation 控制
        return session;
    }

    public void CancelCurrent() => _current?.Cancel();

    private void End()
    {
        store.ActivatedAction = null;
        _current = null;
        // 不重置任务运行态 —— 由 HostTaskRunner 的 finally 块负责
        Ended?.Invoke();
    }
}
