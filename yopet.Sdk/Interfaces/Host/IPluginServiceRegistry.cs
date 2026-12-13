namespace yopet.Sdk;

/// <summary>
/// 插件间能力注册表 —— 一个插件把“我能提供的能力”注册成接口，其它插件按接口取用。
///
/// 设计约束：
/// - 只注册**能力**（例如 <c>IAiChatService</c>），不要把凭据、密钥或内部实现暴露出去；
/// - 注册/注销由提供方在自己的 Cleanup 中负责；
/// - 取不到时返回 null，调用方必须准备降级路径。
/// </summary>
public interface IPluginServiceRegistry
{
    /// <summary>注册（或替换）一个能力实现。</summary>
    void Register<TService>(TService service, string owner) where TService : class;

    /// <summary>仅当当前实现属于 <paramref name="owner"/> 时注销，避免误删后来者。</summary>
    void Unregister<TService>(string owner) where TService : class;

    /// <summary>按接口取用能力；未注册返回 null。</summary>
    TService? Get<TService>() where TService : class;

    bool IsRegistered<TService>() where TService : class;
}
