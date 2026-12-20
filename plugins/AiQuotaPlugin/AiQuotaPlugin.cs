using AiQuotaPlugin.Ai;
using AiQuotaPlugin.Providers;
using AiQuotaPlugin.Views;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Sdk.Ai;

namespace AiQuotaPlugin;

/// <summary>
/// 额度查询插件 —— 汇总多个 AI 服务的余额 / 订阅用量。
///
/// 插件主体只负责：配置面板装配、菜单入口、定时调度与结果聚合；
/// 「怎么查某个服务」由 <see cref="IQuotaProvider"/> 实现类各自负责（Providers 目录），
/// 新增来源只需加一个类，无需改动本文件。
/// </summary>
[Plugin("额度查询", Version = "3.1.0",
    Description = "查询 DeepSeek 余额与 OpenCode Go 订阅用量，并向其它插件提供 AI 对话能力",
    SupportedPlatforms = PluginPlatforms.All,
    Permissions = PluginPermissions.Network | PluginPermissions.Filesystem | PluginPermissions.Ui | PluginPermissions.Scheduler | PluginPermissions.Process)]
public class AiQuotaPlugin : PluginBase
{
    public AiQuotaPlugin(PluginContext context)
        : base(context)
    {
    }

    // ── 插件级配置键（来源自己的键在各 Provider 中定义） ──
    private const string KeyAutoQuery = "deepseek_auto_query";
    private const string KeyInterval = "deepseek_interval";
    private const string KeyTimeoutSeconds = "quota_timeout_seconds";

    private const string AutoQueryJobId = "quota_auto_query";
    private const string DashboardRefreshJobId = "quota_dashboard_refresh";
    private const int DefaultTimeoutSeconds = 20;

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly List<IQuotaProvider> _providers = new();
    private readonly SemaphoreSlim _queryLock = new(1, 1);

    private IPluginHost? _host;
    private AiChatService? _aiChatService;

    public override string Name => T("Name");
    public override string Description => T("Description");

    private static HttpClient CreateHttpClient()
    {
        // 超时由每次查询的 CancellationToken 控制（设置中心可调），这里不写死
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("yopet-quota/3.0");
        return client;
    }

    // ──────────────────────────────────────────────
    //  初始化
    // ──────────────────────────────────────────────

    public override async Task InitializeAsync(IPluginHost host)
    {
        _host = host;
        await base.InitializeAsync(host);

        DiscoverProviders();
        RegisterConfig(host);

        // 把「AI 对话能力」注册给其它插件（只传能力，不传 Key）
        _aiChatService = new AiChatService(
            GetConfig,
            Logger,
            new IAiChatProvider[]
            {
                new OpenCodeGoChatProvider(Http, GetConfig, key => T(key)),
                new DeepSeekChatProvider(Http, GetConfig, key => T(key)),
                new AgentChatProvider(GetConfig, key => T(key)),
            });
        host.Services.Register<IAiChatService>(_aiChatService, Name);
        Logger.Info($"AI 能力已注册：{string.Join(", ", _aiChatService.Providers.Select(provider => provider.Id + (provider.Configured ? "" : "(未配置)")))}");

        host.ConfigValueChanged += OnConfigChanged;

        host.RegisterAction(new PluginAction
        {
            Name = T("DashboardAction"),
            Emoji = "📊",
            Description = T("DashboardDesc"),
            Group = T("Group"),
            Display = LocalizedDisplay.Of(
                name: () => T("DashboardAction"),
                group: () => T("Group"),
                description: () => T("DashboardDesc")),
            Target = ActionTarget.ContextMenu,
            Callback = async () => await ShowDashboardAsync(host),
        });

        RestartTimerIfNeeded();

        Logger.Info($"额度查询插件 v3.1 已加载，来源: {string.Join(", ", _providers.Select(p => p.Id))}");
    }

    public override Task CleanupAsync()
    {
        if (_host != null)
        {
            Scheduler.Unregister(AutoQueryJobId);
            Scheduler.Unregister(DashboardRefreshJobId);
            _host.ConfigValueChanged -= OnConfigChanged;
            _host.Services.Unregister<IAiChatService>(Name);
        }

        _aiChatService = null;
        return base.CleanupAsync();
    }

    /// <summary>
    /// 发现程序集里所有额度来源。新增服务只需实现 <see cref="IQuotaProvider"/>
    /// 并提供 <c>(QuotaProviderContext)</c> 构造函数，这里会自动加载。
    /// </summary>
    private void DiscoverProviders()
    {
        _providers.Clear();

        var context = new QuotaProviderContext
        {
            GetConfig = GetConfig,
            Localize = key => T(key),
            Http = Http,
            Log = message => Logger.Info(message),
            LogError = (message, ex) => Logger.Error(message, ex),
        };

        foreach (var type in GetType().Assembly.GetTypes())
        {
            if (type.IsAbstract || type.IsInterface
                || !typeof(IQuotaProvider).IsAssignableFrom(type))
                continue;

            try
            {
                if (Activator.CreateInstance(type, context) is IQuotaProvider provider)
                    _providers.Add(provider);
                else
                    Logger.Warn($"额度来源 {type.FullName} 缺少 (QuotaProviderContext) 构造函数，已跳过");
            }
            catch (Exception ex)
            {
                Logger.Error($"创建额度来源失败 [{type.FullName}]", ex);
            }
        }

        _providers.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    /// <summary>把各来源的配置项与插件级的定时项拼成一个配置面板。</summary>
    private void RegisterConfig(IPluginHost host)
    {
        var fields = new List<PluginConfigField>();
        var groups = new List<PluginConfigGroup>();

        foreach (var provider in _providers)
        {
            var providerFields = provider.ConfigFields.ToList();
            if (providerFields.Count == 0) continue;

            fields.AddRange(providerFields);
            groups.Add(new PluginConfigGroup
            {
                Title = provider.DisplayName,
                Emoji = provider.Emoji,
                Description = provider.GroupDescription,
                FieldKeys = providerFields.Select(f => f.Key).ToList(),
            });
        }

        fields.Add(new PluginConfigField
        {
            Key = KeyAutoQuery,
            Label = T("AutoQueryLabel"),
            Type = PluginConfigFieldType.Boolean,
            DefaultValue = "false",
            Description = T("AutoQueryDesc"),
        });
        fields.Add(new PluginConfigField
        {
            Key = KeyInterval,
            Label = T("IntervalLabel"),
            Type = PluginConfigFieldType.Number,
            DefaultValue = "30",
            MinValue = 1,
            MaxValue = 180,
            Description = T("IntervalDesc"),
        });
        groups.Add(new PluginConfigGroup
        {
            Title = T("GroupSchedule"),
            Emoji = "⏱️",
            Description = T("GroupScheduleDesc"),
            FieldKeys = [KeyAutoQuery, KeyInterval],
        });

        fields.Add(new PluginConfigField
        {
            Key = AiCredentials.ShareEnabled,
            Label = T("ShareLabel"),
            Type = PluginConfigFieldType.Boolean,
            DefaultValue = "true",
            Description = T("ShareDesc"),
        });
        fields.Add(new PluginConfigField
        {
            Key = AiCredentials.AgentCommand,
            Label = T("AgentCommandLabel"),
            Type = PluginConfigFieldType.String,
            DefaultValue = AiCredentials.DefaultAgentCommand,
            Description = T("AgentCommandDesc"),
        });
        groups.Add(new PluginConfigGroup
        {
            Title = T("GroupAi"),
            Emoji = "✨",
            Description = T("GroupAiDesc"),
            FieldKeys = [AiCredentials.ShareEnabled, AiCredentials.AgentCommand],
        });

        host.RegisterConfig(new PluginConfigSection
        {
            Key = "deepseek",                 // 保留旧 key，升级后原配置照常读取
            Title = T("SectionTitle"),
            Emoji = "💰",
            Groups = groups,
            Fields = fields,
        }, Name);
    }

    // ──────────────────────────────────────────────
    //  定时查询
    // ──────────────────────────────────────────────

    private bool IsAutoQueryEnabled => GetConfig(KeyAutoQuery) == "true";

    private int GetQueryIntervalMinutes()
    {
        var value = GetConfig(KeyInterval);
        return int.TryParse(value, out var minutes) && minutes >= 1 ? minutes : 30;
    }

    private int GetTimeoutSeconds()
    {
        var value = GetConfig(KeyTimeoutSeconds);
        return int.TryParse(value, out var seconds) && seconds is >= 5 and <= 120
            ? seconds
            : DefaultTimeoutSeconds;
    }

    private void RestartTimerIfNeeded()
    {
        if (_host == null) return;

        Scheduler.Unregister(AutoQueryJobId);
        if (!IsAutoQueryEnabled) return;

        Scheduler.RegisterInterval(
            AutoQueryJobId,
            TimeSpan.FromMinutes(GetQueryIntervalMinutes()),
            async () =>
            {
                if (!IsAutoQueryEnabled) return;
                await QueryAllAsync(silent: true);
            },
            T("AutoQueryJobDesc"),
            runImmediately: false);
    }

    private void OnConfigChanged(object? sender, string key)
    {
        if (key is KeyAutoQuery or KeyInterval)
            RestartTimerIfNeeded();
    }

    // ──────────────────────────────────────────────
    //  查询编排
    // ──────────────────────────────────────────────

    /// <summary>查询所有已配置的来源，用一条气泡汇总；单个来源失败不影响其它来源。</summary>
    private async Task QueryAllAsync(bool silent)
    {
        var host = _host;
        if (host == null) return;

        await _queryLock.WaitAsync();
        try
        {
            var results = await QueryProvidersAsync();

            var lines = new List<string>();
            var errors = new List<string>();

            foreach (var (provider, result) in results)
            {
                if (result.Snapshot != null)
                    lines.Add(result.Snapshot.Summary);
                if (result.Error != null)
                    errors.Add(string.Format(T("ProviderErrorLine"), provider.DisplayName, result.Error));
            }

            if (lines.Count == 0 && errors.Count == 0)
            {
                if (!silent)
                    host.ShowThought(T("NotConfiguredTitle"), T("NotConfiguredMsg"));
                return;
            }

            // 成功结果无论静默与否都展示；错误仅在手动查询时打扰用户
            if (lines.Count > 0 || !silent)
            {
                host.ShowThought(
                    lines.Count > 0 ? T("QuotaTitle") : T("QueryFailedTitle"),
                    string.Join("\n", lines.Concat(errors)));
                if (lines.Count > 0) host.ShowReaction("💰");
            }
        }
        finally
        {
            _queryLock.Release();
        }
    }

    /// <summary>逐个来源查询；来源内部异常统一降级为一条错误，不中断其它来源。</summary>
    private async Task<List<(IQuotaProvider Provider, QuotaQueryResult Result)>> QueryProvidersAsync()
    {
        var results = new List<(IQuotaProvider, QuotaQueryResult)>();

        foreach (var provider in _providers)
        {
            QuotaQueryResult result;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(GetTimeoutSeconds()));
                result = await provider.QueryAsync(timeout.Token);
            }
            catch (Exception ex)
            {
                Logger.Error($"额度来源 {provider.Id} 查询异常", ex);
                result = QuotaQueryResult.Fail(string.Format(T("NetworkErrorMsg"), ex.Message));
            }

            results.Add((provider, result));
        }

        return results;
    }

    /// <summary>看板：卡片式展示，打开后自动查询，支持刷新与跳转设置。</summary>
    private async Task ShowDashboardAsync(IPluginHost host)
    {
        QuotaDashboardView? view = null;
        view = new QuotaDashboardView(
            LoadCardsAsync,
            openSettings: () => host.ShowConfigDialog("deepseek"),
            localize: T,
            onInitialLoadCompleted: () =>
            {
                // 首次加载完成后再开始 15s 静默刷新：统一走插件调度器，不另建 Timer
                Scheduler.RegisterInterval(
                    DashboardRefreshJobId,
                    TimeSpan.FromSeconds(15),
                    () => Dispatcher.InvokeAsync(
                        () => view is null ? Task.CompletedTask : view.AutoRefreshAsync()),
                    T("DashboardAutoRefreshDesc"),
                    runImmediately: false);
            });

        try
        {
            await host.ShowCustomViewAsync(view, T("DashboardTitle"));
        }
        finally
        {
            // 看板关闭后停止轮询
            Scheduler.Unregister(DashboardRefreshJobId);
        }
    }

    /// <summary>把来源结果整理成看板卡片；未配置的来源直接跳过。</summary>
    private async Task<IReadOnlyList<QuotaCardData>> LoadCardsAsync()
    {
        var cards = new List<QuotaCardData>();

        foreach (var (provider, result) in await QueryProvidersAsync())
        {
            if (result.Snapshot is { } snapshot)
            {
                cards.Add(new QuotaCardData(
                    snapshot.Service,
                    snapshot.Emoji,
                    snapshot.Status,
                    snapshot.Health,
                    snapshot.PrimaryValue,
                    snapshot.PrimaryLabel,
                    snapshot.PrimaryPercent,
                    snapshot.Metrics,
                    snapshot.Reset,
                    null));
            }
            else if (result.Error != null)
            {
                cards.Add(new QuotaCardData(
                    provider.DisplayName,
                    provider.Emoji,
                    T("StatusError"),
                    QuotaHealth.Critical,
                    "—",
                    "",
                    null,
                    Array.Empty<QuotaMetric>(),
                    "—",
                    result.Error));
            }
        }

        return cards;
    }
}
