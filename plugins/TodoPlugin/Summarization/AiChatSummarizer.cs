using TodoPlugin.Mail;
using yopet.Sdk.Ai;

namespace TodoPlugin.Summarization;

/// <summary>
/// 通过宿主 AI 能力（Quota Board 注册的 <see cref="IAiChatService"/>）汇总邮件。
/// 本插件不持有、不读取任何 API Key —— 只提交消息并拿回文本。
/// </summary>
public sealed class AiChatSummarizer : IMailSummarizer
{
    private const int TimeoutSeconds = 120;

    private readonly IAiChatService _ai;
    private readonly AiProviderInfo _provider;
    private readonly string _model;

    public AiChatSummarizer(IAiChatService ai, string? providerId, string? model)
    {
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));

        var configured = ai.Providers.Where(provider => provider.Configured).ToList();
        var selected = !string.IsNullOrWhiteSpace(providerId)
            ? configured.FirstOrDefault(provider =>
                  string.Equals(provider.Id, providerId.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? configured.FirstOrDefault()
            : configured.FirstOrDefault();

        _provider = selected ?? throw new InvalidOperationException("没有可用的 AI 来源");

        _model = string.IsNullOrWhiteSpace(model) ? _provider.DefaultModel : model.Trim();
    }

    public string Name => _provider.Name + " · " + _model;

    public async Task<MailSummary> SummarizeAsync(
        MailItem mail,
        SummarizeContext context,
        CancellationToken cancellationToken)
    {
        var (system, user) = PromptBuilder.Build(mail, context);

        var result = await _ai.ChatAsync(
            new AiChatRequest(
                Messages: new[]
                {
                    new AiChatMessage("system", system),
                    new AiChatMessage("user", user),
                },
                ProviderId: _provider.Id,
                Model: _model,
                Temperature: 0.2,
                TimeoutSeconds: TimeoutSeconds),
            cancellationToken);

        if (!result.Success)
            throw new SummarizerException(result.Error ?? "AI 调用失败");

        return JsonSummaryParser.Parse(result.Content, mail, context, Name);
    }
}
