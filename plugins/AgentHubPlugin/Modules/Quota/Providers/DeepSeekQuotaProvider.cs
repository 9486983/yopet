using System.Net.Http.Headers;
using System.Text.Json;
using AiQuotaPlugin.Ai;
using yopet.Sdk;

namespace AiQuotaPlugin.Providers;

/// <summary>
/// DeepSeek 余额来源 —— 调用官方 <c>/user/balance</c>，返回可用状态与多币种余额。
/// </summary>
public sealed class DeepSeekQuotaProvider : QuotaProviderBase
{
    /// <summary>DeepSeek API Key 配置键（沿用旧键名，升级不丢配置）。</summary>
    public const string ApiKeyConfigKey = AiCredentials.DeepSeekKey;

    /// <summary>余额接口地址（默认官方地址，可改为代理 / 镜像）。</summary>
    public const string EndpointConfigKey = "deepseek_balance_url";

    public const string DefaultBalanceUrl = "https://api.deepseek.com/user/balance";

    public DeepSeekQuotaProvider(QuotaProviderContext context)
        : base(context)
    {
    }

    public override string Id => "DeepSeek";
    public override int Order => 10;
    public override string DisplayName => T("Short");
    public override string Emoji => "🐳";

    // 只暴露用户必须填的一项；接口地址走默认值（配置过老 key 仍然生效）
    public override IReadOnlyList<PluginConfigField> ConfigFields =>
    [
        new()
        {
            Key = ApiKeyConfigKey,
            Label = "API Key",
            Type = PluginConfigFieldType.Password,
            Placeholder = "sk-...",
            Description = T("ApiKeyDesc"),
        },
        new()
        {
            Key = AiCredentials.DeepSeekModels,
            Label = T("ModelsLabel"),
            Type = PluginConfigFieldType.String,
            DefaultValue = AiCredentials.DefaultDeepSeekModels,
            Description = T("ModelsDesc"),
        },
        new()
        {
            Key = AiCredentials.DeepSeekChatUrl,
            Label = T("ChatUrlLabel"),
            Type = PluginConfigFieldType.String,
            Placeholder = AiCredentials.DefaultDeepSeekChatUrl,
            Description = T("ChatUrlDesc"),
        },
    ];

    public override async Task<QuotaQueryResult> QueryAsync(CancellationToken cancellationToken)
    {
        var apiKey = GetConfig(ApiKeyConfigKey)?.Trim();
        if (string.IsNullOrEmpty(apiKey)) return QuotaQueryResult.Empty;

        try
        {
            var endpoint = ResolveEndpoint(EndpointConfigKey, DefaultBalanceUrl);
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var response = await Http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return QuotaQueryResult.Fail(HttpError(response));

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var isAvailable = root.TryGetProperty("is_available", out var available)
                              && available.ValueKind == JsonValueKind.True;

            var amounts = ReadBalances(root);
            var usage = amounts.Count > 0 ? string.Join(" / ", amounts) : L("NoBalanceMsg");
            var status = isAvailable ? L("StatusAvailable") : L("StatusUnavailable");

            return QuotaQueryResult.Ok(new QuotaSnapshot(
                Service: DisplayName,
                Emoji: Emoji,
                Summary: string.Format(L("SummaryLine"), DisplayName, usage),
                Status: status,
                Usage: usage,
                Reset: "—",
                Health: isAvailable ? QuotaHealth.Ok : QuotaHealth.Critical,
                PrimaryValue: usage,
                PrimaryLabel: L("BalanceLabel"),
                PrimaryPercent: null,
                Metrics: Array.Empty<QuotaMetric>()));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return Failure(ex, DisplayName);
        }
    }

    /// <summary>把 balance_infos 里的每种币种余额格式化为 "¥12.34 / $0.50"。</summary>
    private static List<string> ReadBalances(JsonElement root)
    {
        var amounts = new List<string>();
        if (!root.TryGetProperty("balance_infos", out var infos)
            || infos.ValueKind != JsonValueKind.Array)
            return amounts;

        foreach (var info in infos.EnumerateArray())
        {
            var total = info.TryGetProperty("total_balance", out var balanceElement)
                ? balanceElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(total)) continue;

            var currency = info.TryGetProperty("currency", out var currencyElement)
                ? currencyElement.GetString()
                : null;
            amounts.Add(CurrencySymbol(currency) + total);
        }

        return amounts;
    }

    private static string CurrencySymbol(string? currency) => currency?.ToUpperInvariant() switch
    {
        "CNY" or "RMB" => "¥",
        "USD" => "$",
        null or "" => "",
        _ => currency + " ",
    };
}
