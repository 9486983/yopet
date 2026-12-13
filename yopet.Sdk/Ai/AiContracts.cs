namespace yopet.Sdk.Ai;

/// <summary>AI 来源类型。</summary>
public enum AiProviderKind
{
    /// <summary>OpenAI 兼容的聊天接口（OpenCode Go / DeepSeek…）。</summary>
    Chat,

    /// <summary>本机 Agent CLI（opencode run 等）。</summary>
    Agent,
}

/// <summary>
/// 一个可用的 AI 来源。这里只放元数据，**绝不允许**包含 API Key、Token、
/// Authorization 头或任何可还原凭据的字段 —— 调用方只需要知道“能不能用、有哪些模型”。
/// </summary>
public sealed record AiProviderInfo(
    string Id,
    string Name,
    string Emoji,
    AiProviderKind Kind,
    bool Configured,
    IReadOnlyList<string> Models,
    string DefaultModel);

public sealed record AiChatMessage(string Role, string Content);

/// <summary>一次 AI 对话请求；ProviderId / Model 留空时由服务选择默认来源与模型。</summary>
public sealed record AiChatRequest(
    IReadOnlyList<AiChatMessage> Messages,
    string? ProviderId = null,
    string? Model = null,
    double Temperature = 0.2,
    int TimeoutSeconds = 120);

/// <summary>
/// 对话结果。Error 只允许放经过脱敏的说明（HTTP 状态、超时、格式错误），
/// 不允许回显请求头、Key 或完整鉴权信息。
/// </summary>
public sealed record AiChatResult(
    bool Success,
    string Content,
    string ProviderId,
    string Model,
    string? Error = null);

/// <summary>
/// 宿主级 AI 能力 —— 由 Quota Board（AiQuotaPlugin）实现并注册，其它插件通过
/// <c>IPluginHost.Services.Get&lt;IAiChatService&gt;()</c> 使用。
///
/// 安全约定：
/// 1. 调用方永远拿不到 API Key，只能发起对话；
/// 2. 用户可以在 Quota Board 里关闭“允许其它插件调用”；
/// 3. 错误信息必须脱敏；
/// 4. 调用记录里不要写消息正文或凭据。
/// </summary>
public interface IAiChatService
{
    /// <summary>当前来源快照（只含元数据）。</summary>
    IReadOnlyList<AiProviderInfo> Providers { get; }

    /// <summary>发起一次对话；失败返回 <see cref="AiChatResult.Success"/> = false，不向调用方抛凭据异常。</summary>
    Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default);
}
