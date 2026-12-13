namespace yopet.Sdk;

/// <summary>
/// 插件声明自己会用到哪些宿主之外的资源。
///
/// 定位：**知情 + 可审计**，不是沙箱。插件运行在进程内，宿主无法阻止它直接调
/// <c>File.*</c> / <c>Process.Start</c>；但声明可以让用户和日志在插件加载时就看见它要干什么，
/// 也是将来做「按权限禁用」的基础。
/// </summary>
[Flags]
public enum PluginPermissions
{
    /// <summary>只使用宿主提供的能力（气泡、配置、调度），不碰外部资源。</summary>
    None = 0,

    /// <summary>读写用户文件（拖放处理、扫描目录、写缓存）。</summary>
    Filesystem = 1 << 0,

    /// <summary>启动或结束外部进程（脚本、外部程序、PowerShell）。</summary>
    Process = 1 << 1,

    /// <summary>访问网络（额度查询、更新检查）。</summary>
    Network = 1 << 2,

    /// <summary>读写剪贴板。</summary>
    Clipboard = 1 << 3,

    /// <summary>打开自己的界面（自定义页面、列表弹窗）。</summary>
    Ui = 1 << 4,

    /// <summary>注册定时任务 / 后台轮询。</summary>
    Scheduler = 1 << 5,
}
