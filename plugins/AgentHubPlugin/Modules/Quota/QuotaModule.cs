using System.Text.Json.Nodes;
using Avalonia.Controls;
using AiQuotaPlugin.Ai;
using AiQuotaPlugin.Providers;
using AiQuotaPlugin.Views;
using yopet.Sdk;
using yopet.Sdk.Ai;

namespace AgentHubPlugin.Modules;

/// <summary>
/// 订阅额度模块（原 AiQuotaPlugin）—— 汇总多个 AI 服务的余额 / 订阅用量，
/// 并通过 <see cref="IAiChatService"/> 向其它插件提供 AI 对话能力。
///
/// 模块只负责：配置面板装配、定时调度、结果聚合与能力注册；
/// 「怎么查某个服务」由 <see cref="IQuotaProvider"/> 实现类各自负责（Providers 目录），
/// 新增来源只需加一个类，无需改动本文件。
/// </summary>
internal sealed class QuotaModule : IDisposable
{
    /// <summary>模块总开关：缺省开启；关闭后不注册 AI 能力、不再定时查询。</summary>
    public const string EnabledKey = "hub_quota_enabled";

    /// <summary>
    /// 能力归属的稳定常量 —— 不随界面语言变化，避免切换语言后注销对不上而残留。
    /// （原实现用本地化的 <c>Name</c>，切到英文后 Unregister 失败。）
    /// </summary>
    public const string Owner = AgentHubPlugin.OwnerId;

    // ── 模块级配置键（来源自己的键在各 Provider 中定义） ──
    private const string KeyAutoQuery = "deepseek_auto_query";
    private const string KeyInterval = "deepseek_interval";
    private const string KeyTimeoutSeconds = "quota_timeout_seconds";

    private const string AutoQueryJobId = "quota_auto_query";
    private const int DefaultTimeoutSeconds = 20;
    private static readonly TimeSpan BubbleDuration = TimeSpan.FromSeconds(8);

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly PluginContext _context;
    private readonly List<IQuotaProvider> _providers = new();
    private readonly SemaphoreSlim _queryLock = new(1, 1);

    private IPluginHost? _host;
    private QuotaBubbleView? _bubbleView;
    private AiChatService? _aiChatService;
    private ILocalizer _t = NullLocalizer.Instance;
    private IPluginLogger _log = NullPluginLogger.Instance;

    public QuotaModule(PluginContext context) => _context = context;

    /// <summary>模块总开关（实时读取配置）。</summary>
    public bool IsEnabled => !IsFalse(GetConfig(EnabledKey));

    /// <summary>原 AiQuotaPlugin 词条本地化器（由 Initialize 注入宿主根本地化器派生）。</summary>
    public ILocalizer Localizer => _t;

    private static HttpClient CreateHttpClient()
    {
        // 超时由每次查询的 CancellationToken 控制（设置中心可调），这里不写死
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("yopet-quota/3.0");
        return client;
    }

    private string? GetConfig(string key) => _context.Config.Get(key);

    private string T(string key) => _t.Get(key);

    // ──────────────────────────────────────────────
    //  初始化 / 清理
    // ──────────────────────────────────────────────

    public void Initialize(IPluginHost host, string ownerName)
    {
        _host = host;
        // 旧词条前缀保持不变：Localization.AiQuotaPlugin.*
        _t = host.Localizer.For("Localization.AiQuotaPlugin");
        _log = _context.Logger.For("Quota");

        // 首次运行生成可编辑的 AI 来源配置模板（已有文件不覆盖）
        AiProviderCatalog.EnsureUserFile(message => _log.Info(message));

        DiscoverProviders();
        RegisterConfig(host, ownerName);

        host.ConfigValueChanged += OnConfigChanged;

        if (IsEnabled) StartService();

        _log.Info($"订阅额度模块已加载，来源: {string.Join(", ", _providers.Select(p => p.Id))}");
    }

    public void Dispose()
    {
        var host = _host;
        if (host != null)
        {
            _context.Scheduler.Unregister(AutoQueryJobId);
            _context.Scheduler.Unregister(DashboardRefreshJobId);
            host.ConfigValueChanged -= OnConfigChanged;
            host.Services.Unregister<IAiChatService>(Owner);
        }

        _aiChatService = null;
        _host = null;
    }

    /// <summary>看板 15 秒静默刷新用的 jobId —— 由于入口在打开/关闭中心页面时注册与反注册。</summary>
    public const string DashboardRefreshJobId = "quota_dashboard_refresh";

    /// <summary>上线 / 恢复额度模块：注册 AI 对话能力并恢复定时查询。</summary>
    private void StartService()
    {
        var host = _host;
        if (host == null) return;

        if (_aiChatService == null)
        {
            // AI 来源不再写死：内置默认 + ai-providers.json 覆盖/追加 + 本机 CLI 自动探测
            var chatProviders = AiProviderCatalog.BuildChatProviders(
                GetConfig,
                key => T(key),
                Http,
                log: message => _log.Info(message));

            // 把「AI 对话能力」注册给其它插件（只传能力，不传 Key）
            _aiChatService = new AiChatService(GetConfig, _log, chatProviders);
            host.Services.Register<IAiChatService>(_aiChatService, Owner);
            _log.Info($"AI 能力已注册：{string.Join(", ", _aiChatService.Providers.Select(provider => provider.Id + (provider.Configured ? "" : "(未配置)")))}");
        }

        RestartTimerIfNeeded();
    }

    /// <summary>关闭额度模块：注销 AI 能力、停掉定时查询。</summary>
    private void StopService()
    {
        _host?.Services.Unregister<IAiChatService>(Owner);
        _aiChatService = null;
        _context.Scheduler.Unregister(AutoQueryJobId);
        _context.Scheduler.Unregister(DashboardRefreshJobId);
    }

    private void OnConfigChanged(object? sender, string key)
    {
        if (key == EnabledKey)
        {
            if (IsEnabled) StartService();
            else StopService();
            return;
        }

        if (key is KeyAutoQuery or KeyInterval)
            RestartTimerIfNeeded();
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
            Log = message => _log.Info(message),
            LogError = (message, ex) => _log.Error(message, ex),
        };

        foreach (var type in typeof(QuotaModule).Assembly.GetTypes())
        {
            if (type.IsAbstract || type.IsInterface
                || !typeof(IQuotaProvider).IsAssignableFrom(type))
                continue;

            try
            {
                if (Activator.CreateInstance(type, context) is IQuotaProvider provider)
                    _providers.Add(provider);
                else
                    _log.Warn($"额度来源 {type.FullName} 缺少 (QuotaProviderContext) 构造函数，已跳过");
            }
            catch (Exception ex)
            {
                _log.Error($"创建额度来源失败 [{type.FullName}]", ex);
            }
        }

        _providers.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    /// <summary>把各来源的配置项与模块级的定时项拼成一个配置面板（沿用旧分区 key <c>deepseek</c>）。</summary>
    private void RegisterConfig(IPluginHost host, string ownerName)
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
        }, ownerName);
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
        var host = _host;
        if (host == null) return;

        _context.Scheduler.Unregister(AutoQueryJobId);
        if (!IsEnabled || !IsAutoQueryEnabled) return;

        _context.Scheduler.RegisterInterval(
            AutoQueryJobId,
            TimeSpan.FromMinutes(GetQueryIntervalMinutes()),
            async () =>
            {
                if (!IsEnabled || !IsAutoQueryEnabled) return;
                await QueryAllAsync(silent: true);
            },
            T("AutoQueryJobDesc"),
            runImmediately: false);
    }

    // ──────────────────────────────────────────────
    //  查询编排
    // ──────────────────────────────────────────────

    /// <summary>查询所有已配置的来源，用一条气泡汇总；单个来源失败不影响其它来源。</summary>
    /// <param name="silent">定时查询：成功才展示、不插队、不打扰失败结果。</param>
    /// <param name="showSkeleton">先弹出骨架气泡再查询；加载完成后原地更新同一个气泡内容。</param>
    public async Task QueryAllAsync(bool silent, bool showSkeleton = false)
    {
        var host = _host;
        if (host == null) return;

        QuotaBubbleView? bubbleView = null;
        if (showSkeleton)
        {
            bubbleView = await _context.Dispatcher.InvokeAsync(() =>
            {
                _bubbleView ??= new QuotaBubbleView(T);
                _bubbleView.ShowSkeleton();
                return _bubbleView;
            });
            host.ShowBubbleContent(bubbleView, T("QuotaTitle"), duration: null, prioritize: !silent);
        }

        await _queryLock.WaitAsync();
        try
        {
            var results = await QueryProvidersAsync();

            var cards = new List<QuotaCardData>();
            foreach (var (provider, result) in results)
            {
                if (result.Snapshot != null || result.Error != null)
                    cards.Add(ToCardData(provider, result));
            }

            var successCount = cards.Count(card => card.Error == null);
            if (cards.Count == 0)
            {
                if (!silent)
                {
                    if (bubbleView != null)
                    {
                        // 同一个内容控件原地换成未配置提示，避免从骨架切到另一颗气泡
                        await _context.Dispatcher.InvokeAsync(() => bubbleView.ShowMessage(T("NotConfiguredMsg")));
                        host.ShowBubbleContent(
                            bubbleView,
                            T("NotConfiguredTitle"),
                            BubbleDuration,
                            prioritize: !silent);
                    }
                    else
                    {
                        host.ShowThought(T("NotConfiguredTitle"), T("NotConfiguredMsg"));
                    }
                }
                return;
            }

            // 成功结果无论静默与否都展示；错误仅在手动查询时打扰用户
            if (successCount > 0 || !silent)
            {
                var title = successCount > 0 ? T("QuotaTitle") : T("QueryFailedTitle");
                Control content;
                if (bubbleView != null)
                {
                    // 原地更新内部内容，内容引用不变 → 气泡只弹一次，不重播入场动画
                    await _context.Dispatcher.InvokeAsync(() => bubbleView.ShowCards(cards));
                    content = bubbleView;
                }
                else
                {
                    // 气泡里显示和看板同样的卡片样式，不再拼纯文本
                    content = await _context.Dispatcher.InvokeAsync(
                        () => QuotaCardFactory.BuildBubbleSummary(cards, T));
                }

                host.ShowBubbleContent(
                    content,
                    title,
                    BubbleDuration,
                    prioritize: !silent);
                if (successCount > 0) host.ShowReaction("💰");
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
                _log.Error($"额度来源 {provider.Id} 查询异常", ex);
                result = QuotaQueryResult.Fail(string.Format(T("NetworkErrorMsg"), ex.Message));
            }

            results.Add((provider, result));
        }

        return results;
    }

    /// <summary>把来源结果整理成看板卡片；未配置的来源直接跳过。</summary>
    public async Task<IReadOnlyList<QuotaCardData>> LoadCardsAsync()
    {
        var cards = new List<QuotaCardData>();

        foreach (var (provider, result) in await QueryProvidersAsync())
        {
            if (result.Snapshot != null || result.Error != null)
                cards.Add(ToCardData(provider, result));
        }

        return cards;
    }

    /// <summary>单个来源结果统一转成卡片数据：看板与气泡共用，避免两套映射。</summary>
    private QuotaCardData ToCardData(IQuotaProvider provider, QuotaQueryResult result)
    {
        if (result.Snapshot is { } snapshot)
        {
            return new QuotaCardData(
                snapshot.Service,
                snapshot.Emoji,
                snapshot.Status,
                snapshot.Health,
                snapshot.PrimaryValue,
                snapshot.PrimaryLabel,
                snapshot.PrimaryPercent,
                snapshot.Metrics,
                snapshot.Reset,
                null);
        }

        return new QuotaCardData(
            provider.DisplayName,
            provider.Emoji,
            T("StatusError"),
            QuotaHealth.Critical,
            "—",
            "",
            null,
            Array.Empty<QuotaMetric>(),
            "—",
            result.Error ?? "");
    }

    /// <summary>供 MCP 工具 <c>get_quota</c> 调用的订阅摘要（JSON）：DeepSeek 余额 + OpenCode Go 用量。</summary>
    public async Task<string> GetSummaryJsonAsync()
    {
        if (_host == null)
        {
            return new JsonObject
            {
                ["ok"] = false,
                ["error"] = "订阅额度模块尚未初始化",
            }.ToJsonString();
        }

        if (!IsEnabled)
        {
            return new JsonObject
            {
                ["ok"] = false,
                ["error"] = "订阅额度模块已关闭（hub_quota_enabled=false）",
            }.ToJsonString();
        }

        await _queryLock.WaitAsync();
        try
        {
            var results = await QueryProvidersAsync();
            var items = new JsonArray();
            var hasProvider = false;

            foreach (var (provider, result) in results)
            {
                if (result.Snapshot is { } snapshot)
                {
                    hasProvider = true;
                    items.Add(new JsonObject
                    {
                        ["id"] = provider.Id,
                        ["service"] = snapshot.Service,
                        ["summary"] = snapshot.Summary,
                        ["status"] = snapshot.Status,
                        ["health"] = snapshot.Health.ToString().ToLowerInvariant(),
                        ["primaryValue"] = snapshot.PrimaryValue,
                        ["primaryLabel"] = snapshot.PrimaryLabel,
                        ["usedPercent"] = snapshot.PrimaryPercent is { } percent
                            ? JsonValue.Create(Math.Round(percent, 1))
                            : null,
                        ["reset"] = snapshot.Reset,
                    });
                }
                else if (result.Error != null)
                {
                    hasProvider = true;
                    items.Add(new JsonObject
                    {
                        ["id"] = provider.Id,
                        ["service"] = provider.DisplayName,
                        ["error"] = result.Error,
                    });
                }
            }

            var payload = new JsonObject
            {
                ["ok"] = true,
                ["providers"] = items,
            };
            if (!hasProvider)
                payload["hint"] = "还没有配置订阅来源：在 yopet 的 Agent 中心 → 订阅 里填 DeepSeek Key，或登录 opencode 以自动读取 OpenCode Go 凭据";

            return payload.ToJsonString();
        }
        finally
        {
            _queryLock.Release();
        }
    }

    private static bool IsFalse(string? value) =>
        string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
}
