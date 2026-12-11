namespace DeepSeekPlugin.Providers;

/// <summary>
/// 额度来源运行时上下文 —— 把插件能力（配置读写、本地化、HTTP、日志）收窄后注入给每个来源，
/// 让来源类只关心"怎么查"，不依赖插件宿主或插件实例。
/// </summary>
public sealed class QuotaProviderContext
{
    /// <summary>读取插件配置值。</summary>
    public required Func<string, string?> GetConfig { get; init; }

    /// <summary>读取插件词条（已带插件名前缀）。</summary>
    public required Func<string, string> Localize { get; init; }

    /// <summary>共享 HTTP 客户端（统一超时与 UA）。</summary>
    public required HttpClient Http { get; init; }

    /// <summary>信息日志。</summary>
    public required Action<string> Log { get; init; }

    /// <summary>错误日志。</summary>
    public required Action<string, Exception?> LogError { get; init; }
}
