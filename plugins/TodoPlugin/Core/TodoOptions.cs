namespace TodoPlugin.Core;

/// <summary>插件配置键 —— 集中定义，避免字符串散落。</summary>
public static class TodoKeys
{
    public const string StoreFile = "todo_store_file";
    public const string ReportDirectory = "todo_report_dir";
    public const string InboxDirectory = "todo_inbox_dir";
    public const string Role = "todo_role";
    public const string FocusKeywords = "todo_focus_keywords";
    public const string WindowHours = "todo_window_hours";
    public const string MaxMails = "todo_max_mails";
    public const string AutoImport = "todo_auto_import";
    public const string Cron = "todo_cron";

    // 高级项：不在设置页显示，保留给愿意手动改配置的用户
    public const string AiProvider = "todo_ai_provider";
    public const string AiModel = "todo_ai_model";
}

/// <summary>一次待办导入所需的参数。密钥与模型凭据由宿主 AI 能力统一管理，这里不再保存。</summary>
public sealed class TodoOptions
{
    public const string DefaultCron = "0 8 * * *";

    public const string DefaultFocusKeywords =
        "PLM,BOM,Quotation,报价,配方,Formula,接口,Interface,权限,Roles,审批,Approver,bug,defect,issue,需求,requirement,clarification,enhancement,integration,validation";

    public string StoreFile { get; init; } = "";

    public string ReportDirectory { get; init; } = "";

    public string InboxDirectory { get; init; } = "";

    public string Role { get; init; } = "";

    public IReadOnlyList<string> FocusKeywords { get; init; } = Array.Empty<string>();

    public int WindowHours { get; init; } = 24;

    public int MaxMails { get; init; } = 40;

    public bool AutoImport { get; init; }

    public string Cron { get; init; } = DefaultCron;

    /// <summary>高级项：指定 AI 来源，留空由宿主选择第一个可用来源。</summary>
    public string AiProviderId { get; init; } = "";

    /// <summary>高级项：指定模型，留空用来源默认模型。</summary>
    public string AiModel { get; init; } = "";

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

        var cron = Value(get, TodoKeys.Cron);
        if (cron.Length == 0) cron = DefaultCron;

        return new TodoOptions
        {
            StoreFile = storeFile,
            ReportDirectory = reportDirectory,
            InboxDirectory = inbox,
            Role = Value(get, TodoKeys.Role),
            FocusKeywords = ParseKeywords(Value(get, TodoKeys.FocusKeywords)),
            WindowHours = ParseInt(get, TodoKeys.WindowHours, 24, 1, 168),
            MaxMails = ParseInt(get, TodoKeys.MaxMails, 40, 1, 200),
            AutoImport = string.Equals(get(TodoKeys.AutoImport), "true", StringComparison.OrdinalIgnoreCase),
            Cron = cron,
            AiProviderId = Value(get, TodoKeys.AiProvider),
            AiModel = Value(get, TodoKeys.AiModel),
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
}
