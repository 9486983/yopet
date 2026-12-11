using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using yopet.Sdk;

namespace DeepSeekPlugin.Providers;

/// <summary>
/// OpenCode Go 订阅来源 —— 调用 <c>/inference/go/v1/usage</c>，
/// 返回滚动 / 每周 / 每月三个窗口的用量百分比与重置时间。
///
/// Key 优先取插件配置；留空时可从本机 opencode 登录信息（auth.json 的 opencode-go）自动读取。
/// </summary>
public sealed class OpenCodeGoQuotaProvider : QuotaProviderBase
{
    /// <summary>手动配置的 Go 订阅 Key（留空则尝试自动读取）。</summary>
    public const string ApiKeyConfigKey = "opencode_go_key";

    /// <summary>是否允许自动读取本机 opencode 登录信息。</summary>
    public const string AutoReadConfigKey = "opencode_go_auto_read";

    /// <summary>用量接口地址（默认官方地址，可改为代理 / 镜像）。</summary>
    public const string EndpointConfigKey = "opencode_go_usage_url";

    /// <summary>opencode 登录信息文件路径（留空用默认位置）。</summary>
    public const string AuthFileConfigKey = "opencode_go_auth_file";

    public const string DefaultUsageUrl = "https://opencode.ai/inference/go/v1/usage";

    /// <summary>用量窗口：JSON 属性名 + 词条 key。</summary>
    private static readonly (string Property, string LabelKey)[] Windows =
    [
        ("rolling", "Rolling"),
        ("weekly", "Weekly"),
        ("monthly", "Monthly"),
    ];

    public OpenCodeGoQuotaProvider(QuotaProviderContext context)
        : base(context)
    {
    }

    public override string Id => "OpenCodeGo";
    public override int Order => 20;
    public override string DisplayName => T("Short");
    public override string Emoji => "🤖";

    public override IReadOnlyList<PluginConfigField> ConfigFields =>
    [
        new()
        {
            Key = ApiKeyConfigKey,
            Label = T("KeyLabel"),
            Type = PluginConfigFieldType.Password,
            Placeholder = T("KeyPlaceholder"),
            Description = T("KeyDesc"),
        },
        new()
        {
            Key = AutoReadConfigKey,
            Label = T("AutoReadLabel"),
            Type = PluginConfigFieldType.Boolean,
            DefaultValue = "true",
            Description = T("AutoReadDesc"),
        },
        new()
        {
            Key = EndpointConfigKey,
            Label = T("EndpointLabel"),
            Type = PluginConfigFieldType.String,
            DefaultValue = DefaultUsageUrl,
            Placeholder = DefaultUsageUrl,
            Description = T("EndpointDesc"),
        },
        new()
        {
            Key = AuthFileConfigKey,
            Label = T("AuthFileLabel"),
            Type = PluginConfigFieldType.FilePath,
            Placeholder = DefaultAuthFilePath,
            Description = T("AuthFileDesc"),
        },
    ];

    public override async Task<QuotaQueryResult> QueryAsync(CancellationToken cancellationToken)
    {
        var key = ResolveApiKey();
        if (string.IsNullOrEmpty(key)) return QuotaQueryResult.Empty;

        try
        {
            var endpoint = ResolveEndpoint(EndpointConfigKey, DefaultUsageUrl);
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

            using var response = await Http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return QuotaQueryResult.Fail(HttpError(response));

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("usage", out var usage)
                || usage.ValueKind != JsonValueKind.Object)
                return QuotaQueryResult.Fail(T("NotFoundMsg"));

            var shortParts = new List<string>();
            var detailParts = new List<string>();
            var metrics = new List<QuotaMetric>();
            var allHealthy = true;
            var maxUsed = 0d;
            double? monthlyUsed = null;
            string? monthlyReset = null;

            foreach (var (property, labelKey) in Windows)
            {
                if (!usage.TryGetProperty(property, out var window)
                    || window.ValueKind != JsonValueKind.Object)
                    continue;
                if (!window.TryGetProperty("percent", out var percentElement)
                    || percentElement.ValueKind != JsonValueKind.Number)
                    continue;

                var label = T(labelKey);
                var used = percentElement.GetDouble();
                var remaining = Math.Clamp(100 - used, 0, 100);

                if (window.TryGetProperty("status", out var statusElement)
                    && statusElement.ValueKind == JsonValueKind.String
                    && !string.Equals(statusElement.GetString(), "ok", StringComparison.OrdinalIgnoreCase))
                    allHealthy = false;

                var resetText = ReadResetText(window);
                if (property == "monthly")
                {
                    monthlyUsed = used;
                    if (resetText.Length > 0) monthlyReset = resetText;
                }

                maxUsed = Math.Max(maxUsed, used);
                // 看板把 monthly 作为主指标，其余窗口作为次要指标展示
                if (property != "monthly")
                    metrics.Add(new QuotaMetric(label, used, resetText));
                shortParts.Add(string.Format(T("ShortPart"), label, used));
                detailParts.Add(resetText.Length > 0
                    ? string.Format(T("UsagePart"), label, used, remaining, resetText)
                    : string.Format(T("UsagePartNoReset"), label, used, remaining));
            }

            if (shortParts.Count == 0)
                return QuotaQueryResult.Fail(T("NotFoundMsg"));

            var summary = string.Format(L("SummaryLine"), DisplayName, string.Join(" · ", shortParts));
            if (monthlyReset != null)
                summary += string.Format(L("ResetSuffix"), monthlyReset);

            var health = maxUsed >= 90
                ? QuotaHealth.Critical
                : !allHealthy || maxUsed >= 70
                    ? QuotaHealth.Warning
                    : QuotaHealth.Ok;

            var primary = monthlyUsed ?? maxUsed;

            return QuotaQueryResult.Ok(new QuotaSnapshot(
                Service: DisplayName,
                Emoji: Emoji,
                Summary: summary,
                Status: allHealthy ? L("StatusAvailable") : L("StatusLimited"),
                Usage: string.Join(" · ", detailParts),
                Reset: monthlyReset ?? "—",
                Health: health,
                PrimaryValue: string.Format(T("PercentValue"), primary),
                PrimaryLabel: L("UsedThisMonth"),
                PrimaryPercent: primary,
                Metrics: metrics));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return Failure(ex, DisplayName);
        }
    }

    /// <summary>解析窗口的重置时间（UTC → 本地）。</summary>
    private static string ReadResetText(JsonElement window)
    {
        if (!window.TryGetProperty("resetsAt", out var resetElement)
            || resetElement.ValueKind != JsonValueKind.String)
            return "";

        return DateTimeOffset.TryParse(
            resetElement.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var reset)
            ? reset.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.CurrentCulture)
            : "";
    }

    /// <summary>手动填写的 Key 优先；否则按开关从本机 opencode 登录信息读取。</summary>
    private string? ResolveApiKey()
    {
        var manual = GetConfig(ApiKeyConfigKey)?.Trim();
        if (!string.IsNullOrEmpty(manual)) return manual;
        if (GetConfig(AutoReadConfigKey) == "false") return null;
        return TryReadLocalKey(ResolveAuthFile());
    }

    /// <summary>登录信息文件：优先使用配置值，留空回退 opencode 默认位置。</summary>
    private string ResolveAuthFile()
    {
        var configured = GetConfig(AuthFileConfigKey)?.Trim();
        return string.IsNullOrEmpty(configured) ? DefaultAuthFilePath : configured;
    }

    /// <summary>opencode 默认登录信息位置（遵循 XDG_DATA_HOME）。</summary>
    private static string DefaultAuthFilePath
    {
        get
        {
            var dataRoot = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrWhiteSpace(dataRoot))
            {
                dataRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".local", "share");
            }

            return Path.Combine(dataRoot, "opencode", "auth.json");
        }
    }

    /// <summary>读取 opencode 本地登录信息中的 Go 订阅 Key（只读，不修改原文件）。</summary>
    private static string? TryReadLocalKey(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("opencode-go", out var go)
                && go.TryGetProperty("key", out var key))
                return key.GetString();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"读取 opencode 登录信息失败: {ex.Message}");
        }

        return null;
    }
}
