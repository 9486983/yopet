using yopet.Sdk.Ai;

namespace AiQuotaPlugin.Ai;

/// <summary>DeepSeek 聊天能力（复用额度插件里的 deepseek_api_key）。</summary>
internal sealed class DeepSeekChatProvider : IAiChatProvider
{
    private readonly HttpClient _http;
    private readonly Func<string, string?> _getConfig;
    private readonly Func<string, string> _localize;

    public DeepSeekChatProvider(
        HttpClient http,
        Func<string, string?> getConfig,
        Func<string, string> localize)
    {
        _http = http;
        _getConfig = getConfig;
        _localize = localize;
    }

    public string Id => "deepseek";

    public int Order => 20;

    public AiProviderInfo Info
    {
        get
        {
            var models = AiCredentials.ParseModels(
                _getConfig(AiCredentials.DeepSeekModels),
                AiCredentials.DefaultDeepSeekModels);

            return new AiProviderInfo(
                Id,
                _localize("DeepSeek_Short"),
                "🐳",
                AiProviderKind.Chat,
                !string.IsNullOrWhiteSpace(AiCredentials.ResolveDeepSeekKey(_getConfig)),
                models,
                models[0]);
        }
    }

    public async Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken)
    {
        var key = AiCredentials.ResolveDeepSeekKey(_getConfig);
        if (string.IsNullOrWhiteSpace(key))
            return new AiChatResult(false, "", Id, request.Model ?? "", "DeepSeek 未配置");

        var info = Info;
        var model = string.IsNullOrWhiteSpace(request.Model) ? info.DefaultModel : request.Model.Trim();
        var endpoint = AiCredentials.GetChatUrl(
            _getConfig,
            AiCredentials.DeepSeekChatUrl,
            AiCredentials.DefaultDeepSeekChatUrl);

        return await OpenAiCompatibleClient.ChatAsync(
            _http,
            Id,
            info.Name,
            endpoint,
            key,
            model,
            request.Messages,
            request.Temperature,
            request.TimeoutSeconds,
            null,
            "yopet-ai/1.0",
            cancellationToken);
    }
}
