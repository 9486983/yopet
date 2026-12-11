using Automation.Programs;
using Automation.Scripts;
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
    Description = "定时启停程序、按计划或宠物点击运行脚本")]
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

        Logger.Info("自动化插件已加载：程序定时启停 + 脚本管理");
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
