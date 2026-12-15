namespace TodoPlugin.Core;

/// <summary>插件配置键 —— 集中定义，避免字符串散落。</summary>
public static class TodoKeys
{
    public const string StoreFile = "todo_store_file";
    public const string ReportDirectory = "todo_report_dir";
    public const string Role = "todo_role";
    public const string FocusKeywords = "todo_focus_keywords";
    public const string WindowHours = "todo_window_hours";
    public const string MaxMails = "todo_max_mails";
    public const string AutoImport = "todo_auto_import";
    public const string Cron = "todo_cron";

    // Azure DevOps 数据源
    public const string DevopsEnabled = "todo_devops_enabled";
    public const string DevopsOrg = "todo_devops_org";
    public const string DevopsProject = "todo_devops_project";
    public const string DevopsDays = "todo_devops_days";

    // 高级项：不在设置页显示，保留给愿意手动改配置的用户
    public const string AiProvider = "todo_ai_provider";
    public const string AiModel = "todo_ai_model";
    public const string DevopsPat = "todo_devops_pat";
    public const string MyEmail = "todo_my_email";
    public const string WorkspaceFile = "todo_workspace_file";
}

/// <summary>一次待办导入所需的参数。密钥与模型凭据由宿主 AI 能力统一管理，这里不再保存。</summary>
public sealed class TodoOptions
{
    public const string DefaultCron = "0 8 * * *";

    public const string DefaultDevopsOrg = "1IVCProjectTeam";

    public const string DefaultDevopsProject = "PLM - Product Lifecycle Management";

    public const int DefaultDevopsDays = 14;

    public const string DefaultFocusKeywords =
        "PLM,BOM,Quotation,报价,配方,Formula,接口,Interface,权限,Roles,审批,Approver,bug,defect,issue,需求,requirement,clarification,enhancement,integration,validation";

    public string StoreFile { get; init; } = "";

    public string ReportDirectory { get; init; } = "";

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

    /// <summary>是否同步 Azure DevOps 最近更新的工作项（票据）。</summary>
    public bool DevopsEnabled { get; init; } = true;

    public string DevopsOrg { get; init; } = DefaultDevopsOrg;

    public string DevopsProject { get; init; } = DefaultDevopsProject;

    /// <summary>拉取最近多少天内更新过的票据。</summary>
    public int DevopsDays { get; init; } = DefaultDevopsDays;

    /// <summary>高级项：PAT；留空则使用本机 az login 的登录凭据。</summary>
    public string DevopsPat { get; init; } = "";

    /// <summary>高级项：本人邮箱，用于「我负责的」筛选；留空时从登录账户推断。</summary>
    public string MyEmail { get; init; } = "";

    /// <summary>票据 / 邮件工作区数据文件（与待办文件同目录）。</summary>
    public string WorkspaceFile { get; init; } = "";

    public static TodoOptions FromConfig(Func<string, string?> get)
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
            documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var storeFile = Value(get, TodoKeys.StoreFile);
        if (storeFile.Length == 0) storeFile = Path.Combine(documents, "yopet_todos.json");

        var reportDirectory = Value(get, TodoKeys.ReportDirectory);
        if (reportDirectory.Length == 0) reportDirectory = Path.Combine(documents, "todo_reports");

        var cron = Value(get, TodoKeys.Cron);
        if (cron.Length == 0) cron = DefaultCron;

        var org = Value(get, TodoKeys.DevopsOrg);
        if (org.Length == 0) org = DefaultDevopsOrg;

        var project = Value(get, TodoKeys.DevopsProject);
        if (project.Length == 0) project = DefaultDevopsProject;

        var workspaceFile = Value(get, TodoKeys.WorkspaceFile);
        if (workspaceFile.Length == 0)
        {
            var storeDirectory = Path.GetDirectoryName(storeFile);
            if (string.IsNullOrWhiteSpace(storeDirectory)) storeDirectory = documents;
            workspaceFile = Path.Combine(storeDirectory, "yopet_todo_workspace.json");
        }

        var devopsEnabledRaw = Value(get, TodoKeys.DevopsEnabled);

        return new TodoOptions
        {
            StoreFile = storeFile,
            ReportDirectory = reportDirectory,
            Role = Value(get, TodoKeys.Role),
            FocusKeywords = ParseKeywords(Value(get, TodoKeys.FocusKeywords)),
            WindowHours = ParseInt(get, TodoKeys.WindowHours, 24, 1, 168),
            MaxMails = ParseInt(get, TodoKeys.MaxMails, 40, 1, 200),
            AutoImport = string.Equals(get(TodoKeys.AutoImport), "true", StringComparison.OrdinalIgnoreCase),
            Cron = cron,
            AiProviderId = Value(get, TodoKeys.AiProvider),
            AiModel = Value(get, TodoKeys.AiModel),
            DevopsEnabled = devopsEnabledRaw.Length == 0
                             || string.Equals(devopsEnabledRaw, "true", StringComparison.OrdinalIgnoreCase),
            DevopsOrg = org,
            DevopsProject = project,
            DevopsDays = ParseInt(get, TodoKeys.DevopsDays, DefaultDevopsDays, 1, 90),
            DevopsPat = Value(get, TodoKeys.DevopsPat),
            MyEmail = Value(get, TodoKeys.MyEmail),
            WorkspaceFile = workspaceFile,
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
