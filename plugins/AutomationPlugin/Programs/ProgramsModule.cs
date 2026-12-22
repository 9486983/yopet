using System.Text.Json;
using System.Text.Json.Serialization;
using Automation.Views;
using yopet.Core.Models;
using yopet.Sdk;

namespace Automation.Programs;

/// <summary>
/// 程序定时启停模块（由 <see cref="AutomationPlugin"/> 托管）。
///
/// 让用户为若干外部程序各自配置「每天固定时间」的启停规则：
///   - 时段内运行：到启动时间拉起程序，到停止时间关闭程序；
///   - 仅启动一次：到启动时间拉起程序，不负责关闭。
///
/// 规则以 JSON 形式保存在插件配置中，通过右键菜单的列表弹窗管理；
/// 新增/编辑使用带标签的配置表单（含文件选择、下拉、开关），一次填完所有字段。
/// 停止程序时先优雅关闭（CloseMainWindow），超时再强制结束进程树。
/// </summary>
internal sealed class ProgramsModule : ModuleBase
{
    public ProgramsModule(PluginContext context)
        : base(context)
    {
    }

    /// <summary>由宿主插件调用，执行本模块的初始化。</summary>
    public Task InitAsync(IPluginHost host) => StartAsync(host);

    /// <summary>由宿主插件调用，执行本模块的清理。</summary>
    public Task DisposeAsync()
    {
        StopAsync();
        return Task.CompletedTask;
    }

    private const string RulesKey = "psp_rules";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly List<ScheduleRule> _rules = new();
    private readonly List<string> _registeredJobs = new();
    private readonly ProgramLauncher _launcher = new();

    private IPluginHost? _host;
    private ListDialogConfig? _listConfig;

    private void Log(string message) =>
        Logger.Info(message);

    private void LogWarn(string message) =>
        Logger.Warn(message);

    private void LogError(string message, Exception? ex = null) =>
        Logger.Error(message, ex);

    private void LogLauncher(string message, bool isError)
    {
        if (isError) LogError(message);
        else Log(message);
    }

    // ──────────────────────────────────────────────
    //  初始化 / 清理
    // ──────────────────────────────────────────────

    private Task StartAsync(IPluginHost host)
    {
        _host = host;
        Log("插件初始化");

        LoadRules(host);
        ApplySchedules(host);

        Log("程序定时启停模块已加载");
        return Task.CompletedTask;
    }

    private Task StopAsync()
    {
        if (_host is { } host)
        {
            UnregisterSchedules(host);
        }
        return Task.CompletedTask;
    }

    // ──────────────────────────────────────────────
    //  规则持久化
    // ──────────────────────────────────────────────

    private void LoadRules(IPluginHost host)
    {
        _rules.Clear();
        var json = host.GetConfig(RulesKey);
        if (string.IsNullOrWhiteSpace(json)) return;

        try
        {
            var loaded = JsonSerializer.Deserialize<List<ScheduleRule>>(json, JsonOpts);
            if (loaded != null) _rules.AddRange(loaded);
        }
        catch (Exception ex)
        {
            Logger.Warn($"解析规则失败，已忽略: {ex.Message}");
        }
    }

    private void SaveRules(IPluginHost host)
    {
        try
        {
            host.SetConfig(RulesKey, JsonSerializer.Serialize(_rules, JsonOpts));
        }
        catch (Exception ex)
        {
            Logger.Error("保存规则失败", ex);
        }
    }

    // ──────────────────────────────────────────────
    //  定时任务编排
    // ──────────────────────────────────────────────

    private void ApplySchedules(IPluginHost host)
    {
        UnregisterSchedules(host);

        foreach (var rule in _rules.Where(r => r.Enabled))
        {
            if (string.IsNullOrEmpty(rule.StartCron)) continue;

            var startId = $"psp_{rule.Id}_start";
            Scheduler.Register(startId, rule.StartCron,
                () => OnStartAsync(rule), $"🚀 {rule.Name}");
            _registeredJobs.Add(startId);

            var hasStop = rule.Mode == ScheduleMode.Window && !string.IsNullOrEmpty(rule.StopCron);
            if (hasStop)
            {
                var stopId = $"psp_{rule.Id}_stop";
                Scheduler.Register(stopId, rule.StopCron,
                    () => OnStopAsync(rule), $"🛑 {rule.Name}");
                _registeredJobs.Add(stopId);
            }

            Log($"注册规则「{rule.Name}」mode={rule.Mode} start={rule.StartCron}" +
                (hasStop ? $" stop={rule.StopCron}" : "（无停止任务）"));
        }
    }

    private void UnregisterSchedules(IPluginHost host)
    {
        foreach (var jobId in _registeredJobs)
            Scheduler.Unregister(jobId);
        _registeredJobs.Clear();
    }

    private async Task OnStartAsync(ScheduleRule rule)
    {
        Log($"定时启动触发「{rule.Name}」");
        var (ok, message) = await _launcher.LaunchAsync(rule, LogLauncher);
        if (ok) Log($"定时启动成功「{rule.Name}」");
        else LogError($"定时启动失败「{rule.Name}」: {message}");
    }

    private async Task OnStopAsync(ScheduleRule rule)
    {
        Log($"定时停止触发「{rule.Name}」");
        var outcome = await _launcher.StopAsync(rule, LogLauncher);
        switch (outcome)
        {
            case StopOutcome.Stopped:
                Log($"定时停止成功「{rule.Name}」");
                break;
            case StopOutcome.NotRunning:
                LogWarn($"定时停止跳过「{rule.Name}」: 进程未运行");
                break;
            default:
                LogError($"定时停止失败「{rule.Name}」");
                break;
        }
    }

    // ──────────────────────────────────────────────
    //  编辑器（自定义视图，面向非开发者）
    // ──────────────────────────────────────────────

    /// <summary>打开编辑器；rule 为 null 表示新增。保存后立即重排定时任务。</summary>
    private async Task OpenEditorAsync(IPluginHost host, ScheduleRule? rule)
    {
        var edited = await host.ShowDialogAsync(new ProgramEditorView(rule, T));
        if (edited == null) return;

        var index = _rules.FindIndex(r => r.Id == edited.Id);
        if (index >= 0) _rules[index] = edited;
        else _rules.Add(edited);

        Persist(host);
        ApplySchedules(host);
        host.ShowThought(T("SavedTitle"), string.Format(T("SavedMsg"), edited.Name));
    }

    // ──────────────────────────────────────────────
    //  列表弹窗
    // ──────────────────────────────────────────────

    private async Task ShowRulesAsync(IPluginHost host)
    {
        _listConfig ??= BuildListConfig(host);
        await host.ShowListDialog(_listConfig);
    }

    private ListDialogConfig BuildListConfig(IPluginHost host)
    {
        return new ListDialogConfig
        {
            Title = T("ListTitle"),
            Emoji = "🚀",
            LayoutMode = ListDialogLayoutMode.Table,
            DataSource = () => Task.FromResult(BuildRows()),
            Columns = new()
            {
                new() { Key = "name", Header = T("ColName"), Width = 100 },
                new() { Key = "program", Header = T("ColProgram"), Width = double.NaN },
                new() { Key = "time", Header = T("ColTime"), Width = 105 },
                new() { Key = "mode", Header = T("ColMode"), Width = 80 },
                new() { Key = "status", Header = T("ColStatus"), Width = 110 },
                new()
                {
                    Key = "actions",
                    Header = T("ColAction"),
                    Type = ListColumnType.Action,
                    Width = 100,
                    RowActions = new()
                    {
                        new()
                        {
                            Label = T("ColAction"),
                            Emoji = "⚙️",
                            Type = ListRowActionType.Dropdown,
                            Tooltip = T("ProgramsRowActionTooltip"),
                            Children = new()
                            {
                                new()
                                {
                                    Label = T("RowEdit"),
                                    Emoji = "📝",
                                    Callback = row => EditRuleAsync(host, row["id"]),
                                },
                                new()
                                {
                                    Label = T("RowToggle"),
                                    Emoji = "🔁",
                                    Callback = row => ToggleRuleAsync(host, row["id"]),
                                },
                                new()
                                {
                                    Label = T("RowStartNow"),
                                    Emoji = "▶",
                                    Callback = row => StartNowAsync(host, row["id"]),
                                },
                                new()
                                {
                                    Label = T("RowStopNow"),
                                    Emoji = "⏹",
                                    Callback = row => StopNowAsync(host, row["id"]),
                                },
                                new()
                                {
                                    Label = T("RowDelete"),
                                    Emoji = "🗑",
                                    Callback = row => DeleteRuleAsync(host, row["id"], ask: true),
                                },
                            },
                        },
                    },
                },
            },
            ToolbarActions = new()
            {
                new()
                {
                    Label = T("ToolbarAdd"),
                    Emoji = "➕",
                    IsPrimary = true,
                    Callback = () => NewRuleAsync(host),
                },
                new()
                {
                    Label = T("ToolbarRefresh"),
                    Emoji = "🔄",
                    Callback = () =>
                    {
                        _listConfig?.NotifyDataChanged();
                        host.ShowReaction("🔄");
                        return Task.CompletedTask;
                    },
                },
            },
        };
    }

    /// <summary>列表数据源。空规则时返回一行占位，避免宿主弹窗因空数据自动关闭。</summary>
    private List<Dictionary<string, string>> BuildRows()
    {
        if (_rules.Count == 0)
        {
            return new()
            {
                new()
                {
                    ["id"] = "",
                    ["name"] = T("EmptyHint"),
                    ["program"] = "",
                    ["time"] = "",
                    ["mode"] = "",
                    ["status"] = "",
                },
            };
        }
        return _rules.Select(ToRow).ToList();
    }

    private Dictionary<string, string> ToRow(ScheduleRule rule)
    {
        var name = string.IsNullOrWhiteSpace(rule.Name) ? T("UnnamedRule") : rule.Name;
        var program = string.IsNullOrWhiteSpace(rule.Path)
            ? ""
            : TruncateMiddle(Path.GetFileName(rule.Path), 28);
        var time = rule.Mode == ScheduleMode.Window
            ? string.Format(T("TimeRangeFormat"), rule.StartTime, rule.StopTime)
            : string.Format(T("TimeOnceFormat"), rule.StartTime);
        var status = !rule.Enabled
            ? T("StatusDisabled")
            : _launcher.IsRunning(rule.Id) ? T("StatusRunning") : T("StatusEnabled");

        return new()
        {
            ["id"] = rule.Id,
            ["name"] = name,
            ["program"] = program,
            ["time"] = time,
            ["mode"] = rule.Mode == ScheduleMode.Window ? T("ModeWindow") : T("ModeOnce"),
            ["status"] = status,
        };
    }

    // ──────────────────────────────────────────────
    //  增 / 改 / 删 / 启停
    // ──────────────────────────────────────────────

    private Task NewRuleAsync(IPluginHost host) => OpenEditorAsync(host, null);

    private Task EditRuleAsync(IPluginHost host, string id) =>
        OpenEditorAsync(host, _rules.FirstOrDefault(r => r.Id == id));

    private Task ToggleRuleAsync(IPluginHost host, string id)
    {
        var rule = _rules.FirstOrDefault(r => r.Id == id);
        if (rule == null) return Task.CompletedTask;

        rule.Enabled = !rule.Enabled;
        Persist(host);
        return Task.CompletedTask;
    }

    /// <param name="ask">是否先弹确认框；行内 ConfirmMorph 自己会确认，所以传 false</param>
    private async Task DeleteRuleAsync(IPluginHost host, string id, bool ask)
    {
        var rule = _rules.FirstOrDefault(r => r.Id == id);
        if (rule == null) return;

        if (ask)
        {
            var confirmed = await host.ShowConfirmDialog(
                T("ConfirmDeleteTitle"), string.Format(T("ConfirmDeleteMsg"), rule.Name));
            if (!confirmed) return;
        }

        _rules.Remove(rule);
        Persist(host);
        ApplySchedules(host);
        host.ShowThought(T("DeletedTitle"), string.Format(T("DeletedMsg"), rule.Name));
    }

    private async Task<(bool Ok, string Message)> StartNowAsync(IPluginHost host, string id)
    {
        var rule = _rules.FirstOrDefault(r => r.Id == id);
        if (rule == null) return (false, $"未找到程序规则：{id}");

        Log($"手动启动「{rule.Name}」");
        var (ok, message) = await _launcher.LaunchAsync(rule, LogLauncher);
        _listConfig?.NotifyDataChanged();
        if (ok)
        {
            host.ShowThought(T("StartedTitle"), string.Format(T("StartedMsg"), rule.Name));
            return (true, $"已启动「{rule.Name}」");
        }

        LogError($"手动启动失败「{rule.Name}」: {message}");
        host.ShowThought(T("StartFailedTitle"),
            string.Format(T("StartFailedMsg"), rule.Name, message));
        var reason = message switch
        {
            "PathEmpty" => "未配置程序路径",
            "AlreadyRunning" => "程序已在运行",
            "StartFailed" => "启动进程失败",
            _ => message,
        };
        return (false, $"启动「{rule.Name}」失败：{reason}");
    }

    private async Task<(bool Ok, string Message)> StopNowAsync(IPluginHost host, string id)
    {
        var rule = _rules.FirstOrDefault(r => r.Id == id);
        if (rule == null) return (false, $"未找到程序规则：{id}");

        Log($"手动停止「{rule.Name}」");
        var outcome = await _launcher.StopAsync(rule, LogLauncher);
        _listConfig?.NotifyDataChanged();
        switch (outcome)
        {
            case StopOutcome.Stopped:
                Log($"手动停止成功「{rule.Name}」");
                host.ShowThought(T("StoppedTitle"), string.Format(T("StoppedMsg"), rule.Name));
                return (true, $"已停止「{rule.Name}」");
            case StopOutcome.NotRunning:
                LogWarn($"手动停止跳过「{rule.Name}」: 进程未运行");
                host.ShowThought(T("NotRunningTitle"), string.Format(T("NotRunningMsg"), rule.Name));
                return (false, $"「{rule.Name}」当前未在运行");
            default:
                LogError($"手动停止失败「{rule.Name}」");
                host.ShowThought(T("StopFailedTitle"), string.Format(T("StopFailedMsg"), rule.Name));
                return (false, $"停止「{rule.Name}」失败");
        }
    }

    private void Persist(IPluginHost host)
    {
        SaveRules(host);
        ApplySchedules(host);
        _listConfig?.NotifyDataChanged();
    }

    // ──────────────────────────────────────────────
    //  工具方法
    // ──────────────────────────────────────────────

    /// <summary>中间截断：保留开头 + 扩展名，中间以 ... 代替</summary>
    private static string TruncateMiddle(string name, int maxLen)
    {
        if (name.Length <= maxLen) return name;
        var ext = Path.GetExtension(name);
        var body = Path.GetFileNameWithoutExtension(name);
        var keepFront = Math.Max(6, maxLen - ext.Length - 5);
        var keepTail = Math.Max(3, maxLen - keepFront - 3);
        if (keepFront + keepTail + 3 >= body.Length) return name;
        return body[..keepFront] + "..." + body[^keepTail..] + ext;
    }

    // ──────────────────────────────────────────────
    //  供「自动化中心」调用的入口
    // ──────────────────────────────────────────────

    internal IReadOnlyList<ScheduleRule> Rules => _rules;

    internal bool IsRunning(string id) => _launcher.IsRunning(id);

    internal string DescribeTime(ScheduleRule rule) => rule.Mode == ScheduleMode.Window
        ? string.Format(T("TimeRangeFormat"), rule.StartTime, rule.StopTime)
        : string.Format(T("TimeOnceFormat"), rule.StartTime);

    internal string DescribeStatus(ScheduleRule rule) => !rule.Enabled
        ? T("StatusDisabled")
        : IsRunning(rule.Id) ? T("StatusRunning") : T("StatusEnabled");

    internal Task ShowListAsync(IPluginHost host) => ShowRulesAsync(host);

    internal Task AddAsync(IPluginHost host) => OpenEditorAsync(host, null);

    internal Task EditAsync(IPluginHost host, string id) => EditRuleAsync(host, id);

    internal async Task RunRuleAsync(IPluginHost host, string id) => await StartNowAsync(host, id);

    internal async Task StopRuleAsync(IPluginHost host, string id) => await StopNowAsync(host, id);

    internal async Task<(bool Ok, string Message)> RunRuleForAgentAsync(IPluginHost host, string idOrName)
    {
        var rule = FindRule(idOrName);
        return rule is null
            ? (false, $"未找到程序规则：{idOrName}")
            : await StartNowAsync(host, rule.Id);
    }

    internal async Task<(bool Ok, string Message)> StopRuleForAgentAsync(IPluginHost host, string idOrName)
    {
        var rule = FindRule(idOrName);
        return rule is null
            ? (false, $"未找到程序规则：{idOrName}")
            : await StopNowAsync(host, rule.Id);
    }

    private ScheduleRule? FindRule(string idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName)) return null;
        return _rules.FirstOrDefault(rule => string.Equals(rule.Id, idOrName, StringComparison.OrdinalIgnoreCase))
               ?? _rules.FirstOrDefault(rule => string.Equals(rule.Name, idOrName, StringComparison.OrdinalIgnoreCase));
    }

    internal Task DeleteAsync(IPluginHost host, string id) => DeleteRuleAsync(host, id, ask: false);
}
