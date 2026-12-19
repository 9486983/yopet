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
    private readonly PluginContext _context;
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

    public override async Task CleanupAsync()
    {
        if (_scripts != null)
            await _scripts.DisposeAsync();
        if (_programs != null)
            await _programs.DisposeAsync();

        await base.CleanupAsync();
    }
}
