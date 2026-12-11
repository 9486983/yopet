using System.Globalization;
using yopet.Sdk;

namespace DeepSeekPlugin.Providers;

/// <summary>
/// 额度来源基类 —— 统一本地化 key 约定与配置访问方式。
///
/// 词条约定：来源自有词条使用 <c>{Id}_{Key}</c>（如 <c>OpenCodeGo_Short</c>），
/// 跨来源共用词条（如"正常 / 不可用 / 网络错误"）直接放在插件层，用 <see cref="L"/> 读取。
/// </summary>
public abstract class QuotaProviderBase : IQuotaProvider
{
    protected QuotaProviderBase(QuotaProviderContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
    }

    protected QuotaProviderContext Context { get; }

    public abstract string Id { get; }
    public abstract int Order { get; }
    public abstract string DisplayName { get; }
    public abstract string Emoji { get; }

    /// <summary>分组说明，默认取 <c>{Id}_GroupDesc</c>，没有词条时为空。</summary>
    public virtual string GroupDescription => T("GroupDesc");
    public abstract IReadOnlyList<PluginConfigField> ConfigFields { get; }

    public abstract Task<QuotaQueryResult> QueryAsync(CancellationToken cancellationToken);

    /// <summary>读取本来源的词条（自动加 <c>{Id}_</c> 前缀）。</summary>
    protected string T(string key) => Context.Localize($"{Id}_{key}");

    /// <summary>读取插件级共享词条。</summary>
    protected string L(string key) => Context.Localize(key);

    /// <summary>读取插件配置值。</summary>
    protected string? GetConfig(string key) => Context.GetConfig(key);

    /// <summary>共享 HTTP 客户端。</summary>
    protected HttpClient Http => Context.Http;

    /// <summary>把 HTTP 状态码格式化为统一错误文案。</summary>
    protected string HttpError(HttpResponseMessage response) =>
        string.Format(L("HttpErrorMsg"), ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));

    /// <summary>网络层 / 解析层异常的统一下降级：返回错误而不是抛出。</summary>
    protected QuotaQueryResult Failure(Exception exception, string service)
    {
        Context.LogError($"额度查询失败 [{service}]: {exception.Message}", exception);
        return QuotaQueryResult.Fail(string.Format(L("NetworkErrorMsg"), exception.Message));
    }

    /// <summary>
    /// 解析可配置的接口地址：留空用默认值，格式非法时回退默认值并记一条日志，
    /// 避免用户填错一个地址就再也查不出来。
    /// </summary>
    protected string ResolveEndpoint(string configKey, string defaultUrl)
    {
        var configured = GetConfig(configKey)?.Trim();
        if (string.IsNullOrEmpty(configured)) return defaultUrl;

        if (Uri.TryCreate(configured, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            return configured;

        Context.LogError($"[{Id}] 接口地址无效，已回退默认值: {configured}", null);
        return defaultUrl;
    }
}
