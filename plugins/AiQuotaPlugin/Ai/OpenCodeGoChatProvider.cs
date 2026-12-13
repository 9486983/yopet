using yopet.Sdk.Ai;

namespace AiQuotaPlugin.Ai;

/// <summary>OpenCode Go 订阅的聊天能力。Key 只在内部解析，不进入 <see cref="Info"/>。</summary>
internal sealed class OpenCodeGoChatProvider : IAiChatProvider
{
    private readonly HttpClient _http;
    private readonly Func<string, string?> _getConfig;
    private readonly Func<string, string> _localize;
    private readonly string _sessionId = Guid.NewGuid().ToString();

    public OpenCodeGoChatProvider(
        HttpClient http,
        Func<string, string?> getConfig,
        Func<string, string> localize)
    {
        _http = http;
        _getConfig = getConfig;
        _localize = localize;
    }

    public string Id => "opencode-go";

    public int Order => 10;

    public AiProviderInfo Info
    {
        get
        {
            var models = AiCredentials.ParseModels(
                _getConfig(AiCredentials.OpenCodeGoModels),
                AiCredentials.DefaultOpenCodeGoModels);

            return new AiProviderInfo(
                Id,
                _localize("OpenCodeGo_Short"),
                "🤖",
                AiProviderKind.Chat,
                !string.IsNullOrWhiteSpace(AiCredentials.ResolveOpenCodeGoKey(_getConfig)),
                models,
                models[0]);
        }
    }

    public async Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken)
    {
        var key = AiCredentials.ResolveOpenCodeGoKey(_getConfig);
        if (string.IsNullOrWhiteSpace(key))
            return new AiChatResult(false, "", Id, request.Model ?? "", "OpenCode Go 未配置");

        var info = Info;
        var model = string.IsNullOrWhiteSpace(request.Model) ? info.DefaultModel : request.Model.Trim();
        var endpoint = AiCredentials.GetChatUrl(
            _getConfig,
            AiCredentials.OpenCodeGoChatUrl,
            AiCredentials.DefaultOpenCodeGoChatUrl);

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
            _sessionId,
            "opencode/1.19.5",
            cancellationToken);
    }
}
