using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using TodoPlugin.Mail;

namespace TodoPlugin.Summarization;

/// <summary>
/// 调用 OpenAI 兼容的 chat/completions 接口做单封邮件汇总。
/// OpenCode Go 和 DeepSeek 共用这一个实现，差别只在端点、模型和额外请求头。
/// </summary>
public sealed class OpenAiChatSummarizer : IMailSummarizer
{
    private readonly HttpClient _http;
    private readonly string _endpoint;
    private readonly string _model;
    private readonly string _apiKey;
    private readonly string? _sessionId;
    private readonly string _userAgent;

    public OpenAiChatSummarizer(
        HttpClient http,
        string name,
        string endpoint,
        string apiKey,
        string model,
        string userAgent,
        string? sessionId = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        Name = name;
        _endpoint = endpoint;
        _apiKey = apiKey;
        _model = model;
        _userAgent = userAgent;
        _sessionId = sessionId;
    }

    public string Name { get; }

    public async Task<MailSummary> SummarizeAsync(MailItem mail, SummarizeContext context, CancellationToken cancellationToken)
    {
        var (system, user) = PromptBuilder.Build(mail, context);
        var content = await CompleteAsync(system, user, context.Options.TimeoutSeconds, cancellationToken);
        return JsonSummaryParser.Parse(content, mail, context, Name);
    }

    private async Task<string> CompleteAsync(string system, string user, int timeoutSeconds, CancellationToken cancellationToken)
    {
        Exception? lastError = null;

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
                request.Headers.UserAgent.ParseAdd(_userAgent);
                if (!string.IsNullOrWhiteSpace(_sessionId))
                    request.Headers.TryAddWithoutValidation("x-opencode-session", _sessionId);

                request.Content = JsonContent.Create(new
                {
                    model = _model,
                    messages = new object[]
                    {
                        new { role = "system", content = system },
                        new { role = "user", content = user },
                    },
                    stream = false,
                    temperature = 0.2,
                });

                using var response = await _http.SendAsync(request, timeout.Token);
                var body = await response.Content.ReadAsStringAsync(timeout.Token);

                if (!response.IsSuccessStatusCode)
                {
                    lastError = new SummarizerException(
                        $"{Name} HTTP {(int)response.StatusCode}: {Shorten(body, 240)}");

                    if (IsRetryable(response.StatusCode) && attempt < 2)
                    {
                        await Task.Delay(1200, cancellationToken);
                        continue;
                    }

                    throw lastError;
                }

                using var document = JsonDocument.Parse(body);
                if (!document.RootElement.TryGetProperty("choices", out var choices)
                    || choices.ValueKind != JsonValueKind.Array
                    || choices.GetArrayLength() == 0
                    || !choices[0].TryGetProperty("message", out var message)
                    || !message.TryGetProperty("content", out var contentElement)
                    || contentElement.ValueKind != JsonValueKind.String)
                {
                    throw new SummarizerException($"{Name} 返回内容缺少 choices[0].message.content");
                }

                return contentElement.GetString() ?? "";
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = new SummarizerException($"{Name} 请求超时（{timeoutSeconds}s）");
                if (attempt < 2) continue;
                throw lastError;
            }
            catch (HttpRequestException ex)
            {
                lastError = new SummarizerException($"{Name} 网络错误: {ex.Message}", ex);
                if (attempt < 2)
                {
                    try
                    {
                        await Task.Delay(1200, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }

                    continue;
                }

                throw lastError;
            }
            catch (JsonException ex)
            {
                throw new SummarizerException($"{Name} 返回的 JSON 无法解析: {ex.Message}", ex);
            }
        }

        throw lastError ?? new SummarizerException($"{Name} 请求失败");
    }

    private static bool IsRetryable(System.Net.HttpStatusCode status) =>
        (int)status == 429 || (int)status >= 500;

    private static string Shorten(string text, int max) =>
        string.IsNullOrWhiteSpace(text) ? "" : (text.Length <= max ? text : text[..max] + "…");
}
