using yopet.Sdk;
using yopet.Sdk.Ai;

namespace AiQuotaPlugin.Ai;

/// <summary>
/// 宿主级 AI 能力实现。对外只暴露来源元数据与对话方法；
/// Key 始终留在本插件内部，不进入 <see cref="AiProviderInfo"/>、日志或错误信息。
/// </summary>
internal sealed class AiChatService : IAiChatService
{
    private readonly Func<string, string?> _getConfig;
    private readonly IPluginLogger _log;
    private readonly IReadOnlyList<IAiChatProvider> _providers;

    public AiChatService(
        Func<string, string?> getConfig,
        IPluginLogger log,
        IReadOnlyList<IAiChatProvider> providers)
    {
        _getConfig = getConfig;
        _log = log;
        _providers = providers.OrderBy(provider => provider.Order).ToList();
    }

    public IReadOnlyList<AiProviderInfo> Providers =>
        _providers.Select(provider => provider.Info).ToList();

    public async Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default)
    {
        if (string.Equals(_getConfig(AiCredentials.ShareEnabled), "false", StringComparison.OrdinalIgnoreCase))
            return new AiChatResult(false, "", request.ProviderId ?? "", request.Model ?? "", "AI 能力共享已关闭");

        if (request.Messages.Count == 0)
            return new AiChatResult(false, "", request.ProviderId ?? "", request.Model ?? "", "消息为空");

        var provider = ResolveProvider(request.ProviderId);
        if (provider is null)
            return new AiChatResult(false, "", request.ProviderId ?? "", request.Model ?? "", "没有可用的 AI 来源");

        var info = provider.Info;
        if (!info.Configured)
            return new AiChatResult(false, "", provider.Id, request.Model ?? info.DefaultModel, $"{info.Name} 未配置");

        var model = string.IsNullOrWhiteSpace(request.Model) ? info.DefaultModel : request.Model.Trim();

        // 只记录元数据，不记录消息正文或凭据
        _log.Info($"[AI] provider={provider.Id} model={model} messages={request.Messages.Count}");

        try
        {
            return await provider.ChatAsync(request with { Model = model }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Error($"[AI] provider={provider.Id} model={model} 调用失败", ex);
            return new AiChatResult(false, "", provider.Id, model, Shorten(ex.Message, 240));
        }
    }

    private IAiChatProvider? ResolveProvider(string? requestedId)
    {
        if (!string.IsNullOrWhiteSpace(requestedId))
        {
            return _providers.FirstOrDefault(provider =>
                string.Equals(provider.Id, requestedId.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        return _providers.FirstOrDefault(provider => provider.Info.Configured);
    }

    private static string Shorten(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var value = text.Trim();
        return value.Length <= max ? value : value[..max] + "…";
    }
}
