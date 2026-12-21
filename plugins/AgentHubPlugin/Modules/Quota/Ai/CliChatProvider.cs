using yopet.Sdk.Ai;

namespace AiQuotaPlugin.Ai;

/// <summary>
/// 通用本机 Agent CLI 来源 —— opencode / Claude Code / Codex / Gemini / 用户自定义命令共用；
/// 命令模板、检测条件、展示名都来自 <see cref="AiProviderDefinition"/>。
/// </summary>
internal sealed class CliChatProvider : IAiChatProvider
{
    private readonly AiProviderDefinition _definition;
    private readonly Func<string, string?> _getConfig;
    private readonly Func<string, string> _localize;

    public CliChatProvider(
        AiProviderDefinition definition,
        Func<string, string?> getConfig,
        Func<string, string> localize)
    {
        _definition = definition;
        _getConfig = getConfig;
        _localize = localize;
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
                _definition.Emoji ?? "🖥️",
                AiProviderKind.Agent,
                CliCommand.CanRun(AiProviderResolver.ResolveCommand(_definition, _getConfig)),
                models,
                AiProviderResolver.ResolveDefaultModel(_definition, models));
        }
    }

    public async Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken)
    {
        var command = AiProviderResolver.ResolveCommand(_definition, _getConfig);
        var model = string.IsNullOrWhiteSpace(request.Model) ? "default" : request.Model.Trim();

        if (!CliCommand.CanRun(command))
            return new AiChatResult(false, "", Id, model, $"{DisplayName} 命令不可用");

        var prompt = CliCommand.BuildPrompt(request.Messages);
        var timeout = Math.Clamp(request.TimeoutSeconds + 60, 60, 600);

        try
        {
            var output = await CliCommand.RunAsync(command, prompt, timeout, cancellationToken);
            return new AiChatResult(true, output, Id, model);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AiChatResult(false, "", Id, model, CliCommand.Shorten(ex.Message, 240));
        }
    }
}
