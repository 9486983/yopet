using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using yopet.Sdk.Ai;

namespace AiQuotaPlugin.Ai;

/// <summary>
/// OpenAI 兼容的 chat/completions 调用。OpenCode Go 与 DeepSeek 共用。
/// 错误信息统一脱敏，绝不回显 Authorization / Key。
/// </summary>
internal static class OpenAiCompatibleClient
{
    public static async Task<AiChatResult> ChatAsync(
        HttpClient http,
        string providerId,
        string providerName,
        string endpoint,
        string apiKey,
        string model,
        IReadOnlyList<AiChatMessage> messages,
        double temperature,
        int timeoutSeconds,
        string? sessionId,
        string? sessionHeader,
        string userAgent,
        CancellationToken cancellationToken)
    {
        var timeout = Math.Clamp(timeoutSeconds, 10, 300);
        Exception? lastError = null;

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(timeout));

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                request.Headers.UserAgent.ParseAdd(userAgent);
                if (!string.IsNullOrWhiteSpace(sessionId) && !string.IsNullOrWhiteSpace(sessionHeader))
                    request.Headers.TryAddWithoutValidation(sessionHeader, sessionId);

                request.Content = JsonContent.Create(new
                {
                    model,
                    messages = messages.Select(message => new
                    {
                        role = message.Role,
                        content = message.Content,
                    }),
                    stream = false,
                    temperature,
                });

                using var response = await http.SendAsync(request, cts.Token);
                var body = await response.Content.ReadAsStringAsync(cts.Token);

                if (!response.IsSuccessStatusCode)
                {
                    var error = $"{providerName} HTTP {(int)response.StatusCode}: {Sanitize(body, apiKey)}";
                    lastError = new InvalidOperationException(error);

                    if ((response.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                         || (int)response.StatusCode >= 500) && attempt < 2)
                    {
                        await Task.Delay(1200, cancellationToken);
                        continue;
                    }

                    return Fail(providerId, model, error);
                }

                using var document = JsonDocument.Parse(body);
                if (!document.RootElement.TryGetProperty("choices", out var choices)
                    || choices.ValueKind != JsonValueKind.Array
                    || choices.GetArrayLength() == 0
                    || !choices[0].TryGetProperty("message", out var message)
                    || !message.TryGetProperty("content", out var content)
                    || content.ValueKind != JsonValueKind.String)
                {
                    return Fail(providerId, model, $"{providerName} 返回内容缺少 choices[0].message.content");
                }

                return new AiChatResult(true, content.GetString() ?? "", providerId, model);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = new TimeoutException($"{providerName} 请求超时（{timeout}s）");
                if (attempt < 2) continue;
                return Fail(providerId, model, lastError.Message);
            }
            catch (HttpRequestException ex)
            {
                lastError = new InvalidOperationException($"{providerName} 网络错误: {ex.Message}");
                if (attempt < 2)
                {
                    await Task.Delay(1200, cancellationToken);
                    continue;
                }

                return Fail(providerId, model, Sanitize(lastError.Message, apiKey));
            }
            catch (JsonException)
            {
                return Fail(providerId, model, $"{providerName} 返回的 JSON 无法解析");
            }
        }

        return Fail(providerId, model, Sanitize(lastError?.Message ?? $"{providerName} 请求失败", apiKey));
    }

    private static AiChatResult Fail(string providerId, string model, string error) =>
        new(false, "", providerId, model, error);

    private static string Sanitize(string? text, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var value = text.Trim();
        if (!string.IsNullOrEmpty(apiKey))
            value = value.Replace(apiKey, "***", StringComparison.Ordinal);

        // 防止把整段响应/堆栈塞进气泡
        return value.Length <= 240 ? value : value[..240] + "…";
    }
}
