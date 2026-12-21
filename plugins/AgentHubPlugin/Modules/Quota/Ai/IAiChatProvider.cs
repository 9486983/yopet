using yopet.Sdk.Ai;

namespace AiQuotaPlugin.Ai;

/// <summary>一个可对话的 AI 来源（OpenCode Go / DeepSeek / 本机 Agent）。</summary>
internal interface IAiChatProvider
{
    string Id { get; }

    int Order { get; }

    /// <summary>只含元数据，不含凭据。</summary>
    AiProviderInfo Info { get; }

    Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken);
}
