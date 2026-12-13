using System.Text.Json;

namespace TodoPlugin.Core;

/// <summary>插件配置键 —— 集中定义，避免字符串散落。</summary>
public static class TodoKeys
{
    public const string StoreFile = "todo_store_file";
    public const string ReportDirectory = "todo_report_dir";
    public const string InboxDirectory = "todo_inbox_dir";
    public const string Engine = "todo_engine";
    public const string Model = "todo_model";
    public const string AgentCommand = "todo_agent_command";
    public const string TimeoutSeconds = "todo_timeout_seconds";
    public const string AccountName = "todo_account_name";
    public const string Role = "todo_role";
    public const string FocusKeywords = "todo_focus_keywords";
    public const string WindowHours = "todo_window_hours";
    public const string MaxMails = "todo_max_mails";
    public const string AutoImport = "todo_auto_import";
    public const string Cron = "todo_cron";

    /// <summary>与额度插件共用的 OpenCode Go Key（用户可只配一处）。</summary>
    public const string OpenCodeGoKey = "opencode_go_key";
    public const string OpenCodeGoAutoRead = "opencode_go_auto_read";
    public const string OpenCodeGoAuthFile = "opencode_go_auth_file";

    /// <summary>与额度插件共用的 DeepSeek Key。</summary>
    public const string DeepSeekKey = "deepseek_api_key";
}

/// <summary>一次待办导入 / 汇总所需的全部参数（从插件配置快照而来）。</summary>
public sealed class TodoOptions
{
    public const string DefaultModel = "deepseek-v4.1-flash";
    public const string DefaultAgentCommand = "opencode run --model opencode-go/deepseek-v4.1-flash {prompt}";
    public const string DefaultCron = "0 8 * * *";

    public const string DefaultFocusKeywords =
        "PLM,BOM,Quotation,报价,配方,Formula,接口,Interface,权限,Roles,审批,Approver,bug,defect,issue,需求,requirement,clarification,enhancement,integration,validation";

    public string StoreFile { get; init; } = "";

    public string ReportDirectory { get; init; } = "";

    public string InboxDirectory { get; init; } = "";

    /// <summary>opencode-go / deepseek / agent-cli / offline / auto</summary>
    public string Engine { get; init; } = "opencode-go";

    public string Model { get; init; } = DefaultModel;

    public string AgentCommand { get; init; } = DefaultAgentCommand;

    public int TimeoutSeconds { get; init; } = 120;

    public string AccountName { get; init; } = "";

    public string Role { get; init; } = "";

    public IReadOnlyList<string> FocusKeywords { get; init; } = Array.Empty<string>();

    public int WindowHours { get; init; } = 24;

    public int MaxMails { get; init; } = 40;

    public bool AutoImport { get; init; }

    public string Cron { get; init; } = DefaultCron;

    public string OpenCodeGoKey { get; init; } = "";

    public string DeepSeekKey { get; init; } = "";

    public static TodoOptions FromConfig(Func<string, string?> get)
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
            documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var storeFile = Value(get, TodoKeys.StoreFile);
        if (storeFile.Length == 0) storeFile = Path.Combine(documents, "yopet_todos.json");

        var reportDirectory = Value(get, TodoKeys.ReportDirectory);
        if (reportDirectory.Length == 0) reportDirectory = Path.Combine(documents, "todo_reports");

        var inbox = Value(get, TodoKeys.InboxDirectory);
        if (inbox.Length == 0) inbox = Path.Combine(documents, "email_inbox");

        var engine = Value(get, TodoKeys.Engine);
        if (engine.Length == 0) engine = "opencode-go";

        var model = Value(get, TodoKeys.Model);
        if (model.Length == 0) model = DefaultModel;

        var agentCommand = Value(get, TodoKeys.AgentCommand);
        if (agentCommand.Length == 0) agentCommand = DefaultAgentCommand;

        var cron = Value(get, TodoKeys.Cron);
        if (cron.Length == 0) cron = DefaultCron;

        var openCodeKey = Value(get, TodoKeys.OpenCodeGoKey);
        if (openCodeKey.Length == 0
            && !string.Equals(get(TodoKeys.OpenCodeGoAutoRead), "false", StringComparison.OrdinalIgnoreCase))
        {
            openCodeKey = TryReadOpenCodeKey(Value(get, TodoKeys.OpenCodeGoAuthFile)) ?? "";
        }

        return new TodoOptions
        {
            StoreFile = storeFile,
            ReportDirectory = reportDirectory,
            InboxDirectory = inbox,
            Engine = engine,
            Model = model,
            AgentCommand = agentCommand,
            TimeoutSeconds = ParseInt(get, TodoKeys.TimeoutSeconds, 120, 30, 600),
            AccountName = Value(get, TodoKeys.AccountName),
            Role = Value(get, TodoKeys.Role),
            FocusKeywords = ParseKeywords(Value(get, TodoKeys.FocusKeywords)),
            WindowHours = ParseInt(get, TodoKeys.WindowHours, 24, 1, 168),
            MaxMails = ParseInt(get, TodoKeys.MaxMails, 40, 1, 200),
            AutoImport = string.Equals(get(TodoKeys.AutoImport), "true", StringComparison.OrdinalIgnoreCase),
            Cron = cron,
            OpenCodeGoKey = openCodeKey,
            DeepSeekKey = Value(get, TodoKeys.DeepSeekKey),
        };
    }

    /// <summary>导出的待办日报：&lt;报告目录&gt;/todo-YYYY-MM-DD.md。</summary>
    public string GetReportPath(DateTimeOffset now) =>
        Path.Combine(ReportDirectory, "todo-" + now.ToLocalTime().ToString("yyyy-MM-dd") + ".md");

    private static string Value(Func<string, string?> get, string key) => (get(key) ?? "").Trim();

    private static int ParseInt(Func<string, string?> get, string key, int fallback, int min, int max) =>
        int.TryParse(get(key), out var value) ? Math.Clamp(value, min, max) : fallback;

    private static IReadOnlyList<string> ParseKeywords(string raw)
    {
        var source = raw.Length == 0 ? DefaultFocusKeywords : raw;
        return source
            .Split(new[] { ',', '，', ';', '；', '、', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(keyword => keyword.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>opencode 默认登录信息位置（遵循 XDG_DATA_HOME）。</summary>
    public static string GetDefaultOpenCodeAuthFile()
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

    /// <summary>从 opencode 登录信息里读取 Go 订阅 Key（只读）。</summary>
    public static string? TryReadOpenCodeKey(string? configuredPath)
    {
        var path = string.IsNullOrWhiteSpace(configuredPath)
            ? GetDefaultOpenCodeAuthFile()
            : configuredPath.Trim();

        try
        {
            if (!File.Exists(path)) return null;

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.TryGetProperty("opencode-go", out var go)
                && go.TryGetProperty("key", out var key))
            {
                return key.GetString();
            }
        }
        catch (Exception)
        {
            // 登录信息读不到就当作未配置，后续会回退到其它引擎
        }

        return null;
    }
}
