using System.Text.Encodings.Web;
using System.Text.Json;
using Automation.Programs;
using Automation.Scripts;
using Automation.Views;
using yopet.Core.Models;
using yopet.Sdk;

namespace Automation;

/// <summary>
/// 自动化插件 —— 把原来「程序定时启停」和「脚本管理器」两个插件收成一个入口。
///
/// 插件本身只做生命周期编排，具体能力仍在两个模块里：
///   - <see cref="ProgramsModule"/>：每天固定时段启停外部程序（进程跟踪 + 优雅停止）
///   - <see cref="ScriptsModule"/>：脚本库、定时运行、宠物单击 / 双击绑定
///
/// 合并时保持原有配置键不变（psp_* / cron_* / event_*），升级后历史数据直接可用。
/// </summary>
[Plugin("自动化", Version = "1.0.0",
    Description = "定时启停程序、按计划或宠物点击运行脚本",
    SupportedPlatforms = PluginPlatforms.Windows,
    Permissions = PluginPermissions.Process | PluginPermissions.Filesystem | PluginPermissions.Ui | PluginPermissions.Scheduler)]
public sealed class AutomationPlugin : PluginBase
{
    private static readonly JsonSerializerOptions McpJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly PluginContext _context;
    private IPluginHost? _host;
    private ProgramsModule? _programs;
    private ScriptsModule? _scripts;

    public AutomationPlugin(PluginContext context)
        : base(context)
    {
        _context = context;
    }

    public override string Name => T("Name");

    public override string Description => T("Description");

    public override async Task InitializeAsync(IPluginHost host)
    {
        _host = host;
        await base.InitializeAsync(host);

        _programs = new ProgramsModule(_context);
        _scripts = new ScriptsModule(_context);

        await _programs.InitAsync(host);
        await _scripts.InitAsync(host);

        // 右键菜单只保留一个入口：自动化中心
        host.RegisterAction(new PluginAction
        {
            Name = T("Name"),
            Emoji = "🤖",
            Description = T("Description"),
            Display = LocalizedDisplay.Of(
                name: () => T("Name"),
                description: () => T("Description")),
            Target = ActionTarget.ContextMenu,
            Callback = () => ShowCenterAsync(host),
        });

        Logger.Info("自动化插件已加载：程序定时启停 + 脚本管理");
    }

    /// <summary>自动化中心：定时程序列表 + 脚本入口。</summary>
    private Task ShowCenterAsync(IPluginHost host)
    {
        if (_programs is null || _scripts is null)
            return Task.CompletedTask;

        var view = new AutomationCenterView(
            loadPrograms: () => _programs.Rules
                .Select(rule => new CenterRow(
                    rule.Id,
                    string.IsNullOrWhiteSpace(rule.Name) ? T("UnnamedRule") : rule.Name,
                    _programs.DescribeTime(rule),
                    _programs.DescribeStatus(rule),
                    _programs.IsRunning(rule.Id)))
                .ToList(),
            run: row => _programs.RunRuleAsync(host, row.Id),
            stop: row => _programs.StopRuleAsync(host, row.Id),
            edit: row => _programs.EditAsync(host, row.Id),
            deleteProgram: row => _programs.DeleteAsync(host, row.Id),
            add: () => _programs.AddAsync(host),
            loadScripts: () => _scripts.ListScripts(host)
                .Select(item => new ScriptRowView(item.File, item.Schedule, item.Binding, item.Running))
                .ToList(),
            runScript: row => _scripts.RunNamedAsync(host, row.File),
            scheduleScript: row => _scripts.ScheduleAsync(host, row.File),
            deleteScript: row => _scripts.DeleteAsync(host, row.File),
            bindScript: (row, single) => _scripts.BindAsync(host, row.File, single),
            subscribe: handler =>
            {
                Action wrapper = () => handler();
                _scripts.Changed += wrapper;
                return new ActionDisposable(() => _scripts.Changed -= wrapper);
            },
            dispatcher: Dispatcher,
            localize: T);

        return host.ShowCustomViewAsync(view, T("CenterTitle"));
    }

    // ──────────────────────────────────────────────
    //  Agent / MCP 可调用动作（[McpAction] 声明式暴露）
    // ──────────────────────────────────────────────

    [McpAction("list_program_rules",
        Name = "程序规则列表",
        Description = "列出自动化插件里的「程序定时启停」规则（JSON）：id、名称、程序路径、参数、模式（window/once）、启停时间、是否启用、当前是否运行。",
        Emoji = "🤖")]
    public Task<string> ListProgramRulesAsync()
    {
        return InvokeAsync(() =>
        {
            var (_, programs, _) = RequireModules();
            var rules = programs.Rules.Select(rule => new
            {
                id = rule.Id,
                name = rule.Name,
                path = rule.Path,
                arguments = rule.Arguments,
                workingDir = rule.WorkingDir,
                mode = rule.Mode == ScheduleMode.Once ? "once" : "window",
                startTime = rule.StartTime,
                stopTime = rule.Mode == ScheduleMode.Once ? "" : rule.StopTime,
                enabled = rule.Enabled,
                running = programs.IsRunning(rule.Id),
            }).ToList();

            return JsonSerializer.Serialize(new { count = rules.Count, rules }, McpJsonOptions);
        });
    }

    [McpAction("list_scripts",
        Name = "脚本列表",
        Description = "列出自动化脚本库里的脚本（JSON）：文件名、定时计划、宠物点击绑定与是否正在运行。",
        Emoji = "📜")]
    public Task<string> ListScriptsAsync()
    {
        return InvokeAsync(() =>
        {
            var (host, _, scripts) = RequireModules();
            var items = scripts.ListScripts(host).Select(item => new
            {
                file = item.File,
                schedule = item.Schedule,
                binding = item.Binding,
                running = item.Running,
            }).ToList();

            return JsonSerializer.Serialize(new { count = items.Count, scripts = items }, McpJsonOptions);
        });
    }

    [McpAction("run_program_rule",
        Name = "启动程序规则",
        Description = "立即启动一条「程序定时启停」规则对应的程序，不影响其定时计划。id 可传规则 ID 或规则名称（先调用 list_program_rules 查看）。",
        Emoji = "▶️")]
    public Task<string> RunProgramRuleAsync(
        [McpParameter("规则 ID 或规则名称（可用 list_program_rules 查看）")] string id)
    {
        return InvokeAsync(async () =>
        {
            var (host, programs, _) = RequireModules();
            var (ok, message) = await programs.RunRuleForAgentAsync(host, id);
            return JsonSerializer.Serialize(new { ok, id, message }, McpJsonOptions);
        });
    }

    [McpAction("stop_program_rule",
        Name = "停止程序规则",
        Description = "立即停止一条「程序定时启停」规则对应的程序（优先优雅关闭，超时强杀，不影响定时计划）。id 可传规则 ID 或规则名称。",
        Emoji = "⏹️")]
    public Task<string> StopProgramRuleAsync(
        [McpParameter("规则 ID 或规则名称（可用 list_program_rules 查看）")] string id)
    {
        return InvokeAsync(async () =>
        {
            var (host, programs, _) = RequireModules();
            var (ok, message) = await programs.StopRuleForAgentAsync(host, id);
            return JsonSerializer.Serialize(new { ok, id, message }, McpJsonOptions);
        });
    }

    [McpAction("run_script",
        Name = "运行脚本",
        Description = "立即运行脚本库里的一个脚本并等待结束，返回是否成功及输出摘要（过长会截断）。file 为脚本文件名（先调用 list_scripts 查看）；args 可选，不传时按空参数运行。",
        Emoji = "▶️")]
    public Task<string> RunScriptAsync(
        [McpParameter("脚本文件名（如 backup.ps1，可用 list_scripts 查看）")] string file,
        [McpParameter("传给脚本的参数（可选，默认空）")] string? args = null)
    {
        return InvokeAsync(async () =>
        {
            var (host, _, scripts) = RequireModules();
            var (ok, message) = await scripts.RunScriptForAgentAsync(host, file, args);
            return JsonSerializer.Serialize(new { ok, file, message }, McpJsonOptions);
        });
    }

    private (IPluginHost Host, ProgramsModule Programs, ScriptsModule Scripts) RequireModules()
    {
        var host = _host ?? throw new InvalidOperationException("自动化插件尚未初始化");
        if (_programs is null || _scripts is null)
            throw new InvalidOperationException("自动化模块尚未初始化");
        return (host, _programs, _scripts);
    }

    public override async Task CleanupAsync()
    {
        if (_scripts != null)
            await _scripts.DisposeAsync();
        if (_programs != null)
            await _programs.DisposeAsync();

        _host = null;
        await base.CleanupAsync();
    }
}
