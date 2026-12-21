using yopet.Sdk.Ai;

namespace AiQuotaPlugin.Ai;

/// <summary>
/// 通用 OpenAI 兼容聊天来源 —— 一个类覆盖所有 HTTP 来源（OpenCode Go / DeepSeek / 用户自定义），
/// 差异全部来自 <see cref="AiProviderDefinition"/>（地址、模型、凭据来源）。
/// </summary>
internal sealed class HttpChatProvider : IAiChatProvider
{
    private const string DefaultUserAgent = "yopet-ai/1.0";

    private readonly AiProviderDefinition _definition;
    private readonly Func<string, string?> _getConfig;
    private readonly Func<string, string> _localize;
    private readonly HttpClient _http;
    private readonly string? _sessionId;

    public HttpChatProvider(
        AiProviderDefinition definition,
        Func<string, string?> getConfig,
        Func<string, string> localize,
        HttpClient http)
    {
        _definition = definition;
        _getConfig = getConfig;
        _localize = localize;
        _http = http;

        if (!string.IsNullOrWhiteSpace(definition.SessionHeader))
            _sessionId = Guid.NewGuid().ToString();
    }

    public string Id => _definition.Id;

    public int Order => _definition.Order;

    private string DisplayName => !string.IsNullOrWhiteSpace(_definition.NameKey)
        ? _localize(_definition.NameKey!)
        : !string.IsNullOrWhiteSpace(_definition.Name) ? _definition.Name! : Id;

    public AiProviderInfo Info
    {
        get
        {
            var models = AiProviderResolver.ResolveModels(_definition, _getConfig);
            return new AiProviderInfo(
                Id,
                DisplayName,
                _definition.Emoji ?? "🌐",
                AiProviderKind.Chat,
                !string.IsNullOrWhiteSpace(AiProviderResolver.ResolveKey(_definition, _getConfig)),
                models,
                AiProviderResolver.ResolveDefaultModel(_definition, models));
        }
    }

    public async Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken)
    {
        var key = AiProviderResolver.ResolveKey(_definition, _getConfig);
        if (string.IsNullOrWhiteSpace(key))
            return new AiChatResult(false, "", Id, request.Model ?? "", $"{DisplayName} 未配置");

        var models = AiProviderResolver.ResolveModels(_definition, _getConfig);
        var model = string.IsNullOrWhiteSpace(request.Model)
            ? AiProviderResolver.ResolveDefaultModel(_definition, models)
            : request.Model.Trim();

        var endpoint = AiProviderResolver.ResolveEndpoint(_definition, _getConfig);
        if (string.IsNullOrWhiteSpace(endpoint))
            return new AiChatResult(false, "", Id, model, $"{DisplayName} 未配置接口地址");

        var userAgent = string.IsNullOrWhiteSpace(_definition.UserAgent)
            ? DefaultUserAgent
            : _definition.UserAgent!;

        return await OpenAiCompatibleClient.ChatAsync(
            _http,
            Id,
            DisplayName,
            endpoint,
            key,
            model,
            request.Messages,
            request.Temperature,
            request.TimeoutSeconds,
            _sessionId,
            _definition.SessionHeader,
            userAgent,
            cancellationToken);
    }
}
