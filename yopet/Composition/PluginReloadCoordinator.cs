using yopet.Core.Interfaces;
using yopet.Sdk;
using yopet.Services.PluginHosting;
using yopet.ViewModels;

namespace yopet.Composition;

/// <summary>
/// 插件热重载协调器 —— 互斥防连点，重载全程放后台线程，UI 线程只负责摘/挂动作列表与气泡提示。
/// 从 App 生命周期入口拆出，App 只保留启动编排。
/// </summary>
internal sealed class PluginReloadCoordinator(
    PluginHostImpl pluginHost, ILocalizer localizer, IDispatcherService dispatcher)
{
    private int _reloading;

    /// <summary>
    /// 刷新插件：整个重载流程放在后台线程执行，UI 线程只负责切换动作列表和气泡提示。
    ///
    /// 之前直接在 UI 线程 await ReloadAllAsync：清理、卸载等待（旧代码每个插件阻塞 5 秒 + 反复 GC）、
    /// 重新加载和初始化全部压在同一根 UI 线程上，所以一点「刷新插件」整个宠物就卡死。
    /// </summary>
    public async Task ReloadPluginsAsync(PetViewModel petVm)
    {
        if (Interlocked.Exchange(ref _reloading, 1) == 1) return;

        try
        {
            // 1) 先在 UI 线程松开旧动作引用：否则 VM 还持有旧插件委托，旧程序集无法卸载
            petVm.RefreshPluginActions(null);
            petVm.RefreshFileActions(null);
            petVm.ShowFileDropInfo(
                localizer.Get("Localization.PetWindow.ReloadPluginsRunning"),
                localizer.Get("Localization.PetWindow.ReloadPluginsRunningMsg"));

            // 2) 清理 / 卸载 / 加载 / 初始化全部在后台线程，不占用 UI 线程
            await Task.Run(() => pluginHost.ReloadAllAsync());

            // 3) 回到 UI 线程应用新动作并提示结果
            await dispatcher.InvokeAsync(() =>
            {
                petVm.RefreshPluginActions(pluginHost.PluginActions);
                petVm.RefreshFileActions(pluginHost.FileActions);
                petVm.ShowFileDropInfo(
                    localizer.Get("Localization.PetWindow.ReloadPluginsDone"),
                    string.Format(localizer.Get("Localization.PetWindow.ReloadPluginsDoneMsg"),
                        pluginHost.PluginActions.Count, pluginHost.FileActions.Count));
            });
        }
        catch (Exception ex)
        {
            pluginHost.Logger.Error("插件刷新失败", ex);
            dispatcher.Post(() =>
                petVm.ShowFileDropInfo(
                    localizer.Get("Localization.PetWindow.ReloadPluginsFailed"),
                    ex.Message));
        }
        finally
        {
            Interlocked.Exchange(ref _reloading, 0);
        }
    }

    /// <summary>冷启动插件初始化完成后，在 UI 线程挂上插件注册的动作。</summary>
    public async Task RefreshWhenReadyAsync(Task initTask, PetViewModel petVm)
    {
        try { await initTask; }
        catch { /* 单个插件初始化失败不影响宿主继续展示已有动作 */ }

        dispatcher.Post(() =>
        {
            petVm.RefreshPluginActions(pluginHost.PluginActions);
            petVm.RefreshFileActions(pluginHost.FileActions);
        });
    }
}
