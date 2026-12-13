namespace yopet.Sdk;

/// <summary>多步会话（工作流）宿主 —— 会话期间拖放会自动路由到同名动作。</summary>
public interface IPluginSessionHost
{
    /// <summary>当前活跃会话（无则为 null）</summary>
    ISession? CurrentSession { get; }

    /// <summary>
    /// 启动一个多步会话，同时自动锁定与此会话同名的动作为默认拖放操作。
    /// 后续拖入文件将不再弹出径向菜单，直接路由到该动作的回调。
    /// </summary>
    /// <param name="title">会话标题，需与 <see cref="PluginAction.Name"/> 一致以便自动激活</param>
    ISession StartSession(string title);
}
