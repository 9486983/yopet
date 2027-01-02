namespace yopet.Sdk;

/// <summary>
/// 插件级事件注册接口 —— 自动绑定当前插件名，并在插件卸载时自动反注册。
/// </summary>
public interface IPluginEvents
{
    /// <summary>注册当前插件对指定事件的处理程序；重复注册会覆盖旧处理程序。</summary>
    void Register<T>(string eventName, T handler) where T : Delegate;

    /// <summary>注册事件并声明响应时占用的效果通道（见 <see cref="EventChannelCatalog"/>）；保留两参重载以兼容旧二进制插件。</summary>
    void Register<T>(string eventName, T handler, string? channel) where T : Delegate;

    /// <summary>
    /// 注册「认领型」处理器：事件触发时先按注册顺序询问认领型处理器，返回 true 表示本次事件由当前插件接管，
    /// 宿主不再调用其它插件在该事件上的普通订阅者（也不会报独占通道冲突）；都返回 false 时照旧走普通订阅者。
    /// 适合「满足条件才临时接管」的场景，例如「耳机已连接时，宠物单击气泡换成自己的页面」。
    /// </summary>
    void RegisterClaim(string eventName, Func<bool> handler);

    /// <summary>反注册当前插件对指定事件的处理程序。</summary>
    void Unregister(string eventName);

    /// <summary>反注册当前插件注册的全部事件处理程序。</summary>
    void UnregisterAll();
}
